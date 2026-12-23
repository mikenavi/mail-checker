using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MailChecker.Core.Models;
using MailChecker.Core.Security;

namespace MailChecker.Core.Storage;

public interface ISettingsStore
{
    string SettingsFilePath { get; }
    AppSettings Load();
    void Save(AppSettings settings);
}

/// <summary>
/// Атомарное хранилище настроек в JSON. Не содержит паролей и секретов.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private const int TransientReadAttempts = 3;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new FallbackJsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly IAppLogger _logger;
    private readonly object _sync = new();

    public string SettingsFilePath { get; }

    public JsonSettingsStore(string settingsFilePath, IAppLogger? logger = null)
    {
        SettingsFilePath = settingsFilePath ?? throw new ArgumentNullException(nameof(settingsFilePath));
        _logger = logger ?? NullAppLogger.Instance;
    }

    public static string GetDefaultSettingsPath() => AppPaths.GetSettingsFilePath();

    public AppSettings Load()
    {
        lock (_sync)
        {
            string? json;
            try
            {
                json = ReadSettingsTextWithTransientRetry();
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                var defaults = new AppSettings();
                defaults.Normalize();
                return defaults;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Never treat transient I/O locks or permission errors as corrupt JSON and never
                // return an empty config that could overwrite a working settings.json on the next save.
                _logger.Error("Не удалось прочитать файл настроек JSON (ошибка ввода-вывода или доступа).", ex);
                throw;
            }

            try
            {
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
                if (parsed is null)
                {
                    throw new JsonException("Settings JSON deserialized to null.");
                }

                parsed.Normalize();
                return parsed;
            }
            catch (JsonException ex)
            {
                _logger.Error("Повреждён файл настроек JSON, создаётся резервная копия и применяются значения по умолчанию.", ex);
                TryBackupCorruptedFile();

                var fallback = new AppSettings();
                fallback.Normalize();
                return fallback;
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_sync)
        {
            var copy = settings.Clone();
            copy.Normalize();

            var directory = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                CreateDirectoryWithPrivateMode(directory);
            }

            var json = JsonSerializer.Serialize(copy, SerializerOptions);
            var tempPath = SettingsFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                WriteFileOwnerOnlyAndFlush(tempPath, json);
                File.Move(tempPath, SettingsFilePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* ignore cleanup failure */ }
                }
            }
        }
    }

    private string ReadSettingsTextWithTransientRetry()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllText(SettingsFilePath, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                throw;
            }
            catch (IOException) when (attempt < TransientReadAttempts)
            {
                Thread.Sleep(50 * attempt);
            }
        }
    }

    private void TryBackupCorruptedFile()
    {
        try
        {
            var backupPath = $"{SettingsFilePath}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmssfff}.bak";
            if (File.Exists(backupPath))
            {
                backupPath = $"{SettingsFilePath}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmssfff}.{Guid.NewGuid():N}.bak";
            }

            using var src = new FileStream(SettingsFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var dst = OpenNewOwnerOnlyWriteStream(backupPath);
            src.CopyTo(dst);
            dst.Flush(flushToDisk: true);
        }
        catch
        {
            // ignore backup failure
        }
    }

    private static void CreateDirectoryWithPrivateMode(string directory)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            Directory.CreateDirectory(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return;
        }

        Directory.CreateDirectory(directory);
    }

    private static void WriteFileOwnerOnlyAndFlush(string path, string content)
    {
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        using var stream = OpenNewOwnerOnlyWriteStream(path);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
    }

    private static FileStream OpenNewOwnerOnlyWriteStream(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None
        };

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, options);
    }

    /// <summary>
    /// Serializes enums using camelCase strings like JsonStringEnumConverter, while tolerating
    /// unknown future or manually edited enum values by falling back to the enum's default value
    /// instead of throwing JsonException and discarding the user's configuration.
    /// </summary>
    private sealed class FallbackJsonStringEnumConverter(JsonNamingPolicy namingPolicy) : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        {
            var converterType = typeof(EnumConverter<>).MakeGenericType(typeToConvert);
            return (JsonConverter)Activator.CreateInstance(converterType, namingPolicy)!;
        }

        private sealed class EnumConverter<TEnum>(JsonNamingPolicy policy) : JsonConverter<TEnum>
            where TEnum : struct, Enum
        {
            public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType == JsonTokenType.String)
                {
                    var raw = reader.GetString();
                    if (!string.IsNullOrWhiteSpace(raw) &&
                        Enum.TryParse<TEnum>(raw.Trim(), ignoreCase: true, out var parsed) &&
                        Enum.IsDefined(parsed))
                    {
                        return parsed;
                    }

                    return default;
                }

                if (reader.TokenType == JsonTokenType.Number)
                {
                    if (reader.TryGetInt64(out var numeric))
                    {
                        try
                        {
                            var boxed = Enum.ToObject(typeof(TEnum), numeric);
                            if (boxed is TEnum typed && Enum.IsDefined(typed))
                            {
                                return typed;
                            }
                        }
                        catch
                        {
                            // Fall back to default on out-of-range numeric values.
                        }
                    }

                    return default;
                }

                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    reader.Skip();
                }

                return default;
            }

            public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
            {
                var name = Enum.GetName(value);
                if (name is not null)
                {
                    writer.WriteStringValue(policy.ConvertName(name));
                    return;
                }

                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
            }
        }
    }
}

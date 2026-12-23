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
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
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
            if (!File.Exists(SettingsFilePath))
            {
                var defaults = new AppSettings();
                defaults.Normalize();
                return defaults;
            }

            try
            {
                var json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? new AppSettings();
                parsed.Normalize();
                return parsed;
            }
            catch (Exception ex)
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
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(copy, SerializerOptions);
            var tempPath = SettingsFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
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

    private void TryBackupCorruptedFile()
    {
        try
        {
            var backupPath = $"{SettingsFilePath}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}.bak";
            File.Copy(SettingsFilePath, backupPath, overwrite: true);
        }
        catch
        {
            // ignore backup failure
        }
    }
}

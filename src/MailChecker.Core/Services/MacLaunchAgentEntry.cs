using System.Text;
using System.Xml;
using System.Xml.Linq;
using MailChecker.Core.Storage;

namespace MailChecker.Core.Services;

/// <summary>
/// Builds, parses, and synchronizes per-user macOS LaunchAgent property lists
/// (~/Library/LaunchAgents/org.mailchecker.app.plist).
/// </summary>
public static class MacLaunchAgentEntry
{
    public const string Label = MacPaths.BundleIdentifier;
    public const string AssociatedBundleIdentifier = MacPaths.BundleIdentifier;

    public static string BuildPlistContent(string executablePath)
    {
        var normalized = NormalizeExecutablePath(executablePath);

        var dict = new XElement("dict",
            new XElement("key", "Label"),
            new XElement("string", Label),
            new XElement("key", "ProgramArguments"),
            new XElement("array",
                new XElement("string", normalized),
                new XElement("string", AutoStartCommand.MinimizedArgument)),
            new XElement("key", "RunAtLoad"),
            new XElement("true"),
            new XElement("key", "ProcessType"),
            new XElement("string", "Interactive"),
            new XElement("key", "AssociatedBundleIdentifiers"),
            new XElement("array",
                new XElement("string", AssociatedBundleIdentifier)));

        return FormatPlistDocument(dict);
    }

    /// <summary>
    /// Evaluates an existing LaunchAgent plist against the current executable path.
    /// Missing, malformed, or disabled entries are never turned on automatically.
    /// </summary>
    public static AutoStartSyncPlan Evaluate(string? plistContent, string currentExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(plistContent))
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        var normalizedCurrent = NormalizeExecutablePath(currentExecutablePath);
        if (!TryParseRootDict(plistContent, out var dict) || dict is null)
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        var entries = ReadDictEntries(dict);

        if (entries.TryGetValue("Disabled", out var disabledEl) &&
            string.Equals(disabledEl.Name.LocalName, "true", StringComparison.OrdinalIgnoreCase))
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        if (entries.TryGetValue("RunAtLoad", out var runAtLoadEl) &&
            string.Equals(runAtLoadEl.Name.LocalName, "false", StringComparison.OrdinalIgnoreCase))
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        if (!entries.TryGetValue("ProgramArguments", out var progArgsEl) ||
            !string.Equals(progArgsEl.Name.LocalName, "array", StringComparison.OrdinalIgnoreCase))
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        var args = progArgsEl
            .Elements("string")
            .Select(e => e.Value)
            .ToList();

        if (args.Count == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            return new AutoStartSyncPlan(IsEnabled: false, ShouldUpdate: false, TargetCommand: null);
        }

        var matches = args.Count == 2 &&
                      string.Equals(args[0], normalizedCurrent, StringComparison.Ordinal) &&
                      string.Equals(args[1], AutoStartCommand.MinimizedArgument, StringComparison.Ordinal);

        return new AutoStartSyncPlan(
            IsEnabled: true,
            ShouldUpdate: !matches,
            TargetCommand: normalizedCurrent);
    }

    public static string UpdateProgramArguments(string existingPlistContent, string targetExecutablePath)
    {
        ArgumentNullException.ThrowIfNull(existingPlistContent);
        var normalizedTarget = NormalizeExecutablePath(targetExecutablePath);

        if (!TryParseRootDict(existingPlistContent, out var dict) || dict is null)
        {
            return BuildPlistContent(normalizedTarget);
        }

        var replacementArray = new XElement("array",
            new XElement("string", normalizedTarget),
            new XElement("string", AutoStartCommand.MinimizedArgument));

        var children = dict.Elements().ToList();
        var updated = false;
        for (var i = 0; i < children.Count - 1; i += 2)
        {
            if (string.Equals(children[i].Name.LocalName, "key", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(children[i].Value, "ProgramArguments", StringComparison.Ordinal))
            {
                children[i + 1].ReplaceWith(replacementArray);
                updated = true;
                break;
            }
        }

        if (!updated)
        {
            dict.Add(new XElement("key", "ProgramArguments"), replacementArray);
        }

        return FormatPlistDocument(dict);
    }

    private static string NormalizeExecutablePath(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));
        }

        var trimmed = executablePath.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));
        }

        return trimmed;
    }

    private static bool TryParseRootDict(string plistContent, out XElement? dict)
    {
        dict = null;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null
            };
            using var stringReader = new StringReader(plistContent);
            using var xmlReader = XmlReader.Create(stringReader, settings);
            var doc = XDocument.Load(xmlReader);
            var root = doc.Root;
            if (root is null || !string.Equals(root.Name.LocalName, "plist", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            dict = root.Element("dict");
            return dict is not null;
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<string, XElement> ReadDictEntries(XElement dict)
    {
        var map = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var elements = dict.Elements().ToList();
        for (var i = 0; i < elements.Count - 1; i += 2)
        {
            if (string.Equals(elements[i].Name.LocalName, "key", StringComparison.OrdinalIgnoreCase))
            {
                map[elements[i].Value] = elements[i + 1];
            }
        }

        return map;
    }

    private static string FormatPlistDocument(XElement dict)
    {
        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType(
                "plist",
                "-//Apple//DTD PLIST 1.0//EN",
                "http://www.apple.com/DTDs/PropertyList-1.0.dtd",
                null),
            new XElement("plist",
                new XAttribute("version", "1.0"),
                new XElement(dict)));

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "\t",
            NewLineChars = "\n",
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            OmitXmlDeclaration = false
        };

        using var ms = new MemoryStream();
        using (var writer = XmlWriter.Create(ms, settings))
        {
            doc.Save(writer);
        }

        return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
    }
}

using System.Text.RegularExpressions;

namespace DeckHost.Core.Sharing;

/// <summary>
/// Finds what someone wouldn't want in a layout for everyone: a folder of their computer, a password or token, an e-mail address,
/// an address in their own network, and the names they are signed in with. It would rather take out too much than too little.
/// </summary>
public sealed partial class PrivateText
{
    /// <summary>Names that say nothing about anyone.</summary>
    private static readonly HashSet<string> CommonNames = new(["user", "users", "admin", "administrator", "root", "home", "guest", "default", "localhost", "desktop", "laptop", "pc"], StringComparer.OrdinalIgnoreCase);

    private const int ShortestName = 3;

    private readonly IReadOnlyList<Regex> _names;

    /// <param name="names">Names of the user and the computer.</param>
    public PrivateText(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        _names = [.. names
            .Select(static name => name.Trim())
            .Where(static name => name.Length >= ShortestName && !CommonNames.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(static name => new Regex($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))];
    }

    /// <summary>For this computer and the user who is signed in.</summary>
    public static PrivateText Here { get; } = new([Environment.UserName, Environment.MachineName, Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))]);

    // A drive, a network share, a home folder, or a mounted disk. Not the s:/ of https://.
    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z]:[\\/]|\\\\[^\\\s]|(?<![\w/.])~[\\/]|(?<![\w.:/])/(home|users|root|mnt|media|volumes|private|run|var|tmp)/|file:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OwnPath();

    // Where programs are on every computer.
    [GeneratedRegex(@"(?<![A-Za-z0-9])C:[\\/](Program Files( \(x86\))?|Windows)(?=[\\/])|(?<![\w.:/])/(var/lib/(flatpak|snapd))(?=/)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProgramFolder();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"(?<![\d.])(10\.\d+\.\d+\.\d+|192\.168\.\d+\.\d+|172\.(1[6-9]|2\d|3[01])\.\d+\.\d+)(?![\d.])|://[\w-]+\.(local|lan|home|internal)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OwnNetwork();

    // Long and mixed, as keys and the secret part of a webhook's address are.
    [GeneratedRegex(@"(?<![A-Za-z0-9_-])(?=[A-Za-z_-]*\d)(?=[\d_-]*[A-Za-z])[A-Za-z0-9_-]{24,}", RegexOptions.CultureInvariant)]
    private static partial Regex LongToken();

    /// <summary>Whether a text has something private in it.</summary>
    public bool IsIn(string? text) =>
        !string.IsNullOrWhiteSpace(text) &&
        (HasOwnPath(text) || Email().IsMatch(text) || OwnNetwork().IsMatch(text) || LongToken().IsMatch(text) ||
         Api.ApiSecrets.IsSecretValue(text) || _names.Any(name => name.IsMatch(text)));

    /// <summary>Whether a text names a folder that isn't on every computer.</summary>
    public static bool HasOwnPath(string text) => OwnPath().IsMatch(ProgramFolder().Replace(text, string.Empty));

    /// <summary>Whether a file can be named in a shared layout: a program by its name, or in a folder every computer has.</summary>
    public bool IsOwnFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return IsIn(path) || path.StartsWith('/') && !IsSystemFolder(path);
    }

    private static bool IsSystemFolder(string path) =>
        new[] { "/usr/", "/opt/", "/bin/", "/snap/", "/Applications/", "/System/", "/var/lib/flatpak/" }.Any(folder => path.StartsWith(folder, StringComparison.Ordinal));
}

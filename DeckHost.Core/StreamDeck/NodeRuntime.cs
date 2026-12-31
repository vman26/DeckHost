using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeckHost.Core.StreamDeck;

/// <summary>Node.js couldn't be set up; the message is for the user.</summary>
public sealed class NodeSetupException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>A Node.js to run a plugin with.</summary>
public sealed record NodeProgram(string Path, Version Version);

/// <summary>
/// The Node.js that a plugin runs on: <paramref name="Major"/> or newer, or exactly that version for a plugin
/// that doesn't work on a newer one.
/// </summary>
public readonly record struct NodeWish(int? Major, bool Exact = false);

/// <summary>
/// The Node.js that Stream Deck plugins written in JavaScript run on, as the Stream Deck app brings one
/// along: the user's own when it is new enough, else a copy from nodejs.org that only DeckHost uses
/// (<c>%LocalAppData%/DeckHost/node/v24.x.y</c>, just the program and its license, no npm, nothing on the
/// PATH). It is downloaded the first time a plugin needs it and checked against nodejs.org's SHA-256 list.
/// </summary>
public sealed class NodeRuntime
{
    /// <summary>The oldest Node.js that plugins are run on (the Stream Deck app's own first version).</summary>
    public const int MinimumMajor = 20;

    /// <summary>The long-term support line that is downloaded, unless a plugin's manifest asks for a newer one.</summary>
    public const int DownloadedMajor = 24;

    private const string BaseUrl = "https://nodejs.org/dist/";
    private const string LicenseName = "LICENSE";
    private const string LastCheckName = "last-check";
    private const string UnfinishedPrefix = ".new-";
    private const int BufferSize = 128 * 1024;

    /// <summary>A Node.js package is around 60 MB; something much larger isn't one.</summary>
    private const long MaxPackageBytes = 300L * 1024 * 1024;

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan ProbeAgainDelay = TimeSpan.FromMilliseconds(300);

    private readonly HttpClient _http;
    private readonly string _directory;
    private readonly Action<string, string> _log;
    private readonly Lock _sync = new();
    private readonly Dictionary<(string Program, DateTime Written), Version?> _installedVersions = [];
    private readonly Dictionary<int, Download> _downloads = [];
    private bool _tidied;
    private readonly HashSet<int> _lookedForUpdate = [];

    /// <param name="log">Receives level and message.</param>
    public NodeRuntime(HttpClient http, string? directory = null, Action<string, string>? log = null)
    {
        _http = http;
        _directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeckHost", "node");
        _log = log ?? (static (_, _) => { });
    }

    /// <summary>Waits before a failed download is tried again, in order; DeckHost may start before the network is there.</summary>
    internal IReadOnlyList<TimeSpan> RetryDelays { get; init; } = [TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(15)];

    /// <summary>A download that gets nothing for this long has failed.</summary>
    internal TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How often a newer version of the downloaded Node.js is looked for, when a plugin starts.</summary>
    internal TimeSpan UpdateInterval { get; init; } = TimeSpan.FromDays(14);

    /// <summary>The places a Node.js of the user's own may be, best first.</summary>
    internal Func<IEnumerable<string>> InstalledPrograms { get; init; } = static () => FindInstalledPrograms(Environment.GetEnvironmentVariable("PATH"));

    /// <summary>The version a Node.js program says it is; null when it doesn't run.</summary>
    internal Func<string, Version?> ReadVersion { get; init; } = RunVersion;

    /// <summary>The name of nodejs.org's packages for this computer; null when it has none.</summary>
    internal string? Platform { get; init; } = PlatformOf(
        OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "darwin" : OperatingSystem.IsLinux() ? "linux" : null,
        RuntimeInformation.OSArchitecture);

    private static string ProgramName => OperatingSystem.IsWindows() ? "node.exe" : "node";

    /// <summary>
    /// The program to run a plugin with: the user's own Node.js, else the downloaded one; null when it
    /// has to be downloaded first (<see cref="DownloadAsync"/>).
    /// </summary>
    public NodeProgram? Find(NodeWish wish)
    {
        var minimum = Math.Max(MinimumMajor, wish.Major ?? 0);
        var major = MajorFor(wish);
        lock (_sync)
        {
            foreach (var program in InstalledPrograms())
            {
                // Asking takes a process: once per program, and again when it was updated.
                var key = (program, File.GetLastWriteTimeUtc(program));
                if (!_installedVersions.TryGetValue(key, out var version))
                {
                    version = ReadVersion(program);
                    _installedVersions[key] = version;
                }

                if (version is not null && (wish.Exact ? version.Major == major : version.Major >= minimum))
                {
                    return new NodeProgram(program, version);
                }
            }

            Tidy();
            var downloaded = Downloaded().Where(copy => copy.Version.Major == major).MaxBy(static copy => copy.Version);
            if (downloaded is not null)
            {
                LookForUpdate(major, downloaded.Version);
            }

            return downloaded;
        }
    }

    /// <summary>
    /// Downloads the Node.js for a plugin. Plugins that need the same one share the download.
    /// </summary>
    /// <param name="progress">Called with the percentage, on a background thread.</param>
    /// <exception cref="NodeSetupException">It couldn't be downloaded, or doesn't run here.</exception>
    public async Task DownloadAsync(NodeWish wish, Action<int> progress)
    {
        var major = MajorFor(wish);
        Download download;
        lock (_sync)
        {
            if (!_downloads.TryGetValue(major, out download!))
            {
                download = new Download();
                _downloads[major] = download;
                var started = download;
                started.Task = Task.Run(() => DownloadWithRetriesAsync(major, started));
            }

            download.Progressed += progress;
        }

        try
        {
            await download.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                download.Progressed -= progress;
                if (_downloads.TryGetValue(major, out var current) && ReferenceEquals(current, download))
                {
                    // Done, or failed: the next one who asks tries again.
                    _downloads.Remove(major);
                }
            }
        }
    }

    internal static int MajorFor(NodeWish wish) => wish.Exact ? wish.Major ?? MinimumMajor : Math.Max(DownloadedMajor, wish.Major ?? 0);

    internal static string? PlatformOf(string? system, Architecture architecture) => (system, architecture) switch
    {
        (null, _) => null,
        (_, Architecture.X64) => system + "-x64",
        (_, Architecture.Arm64) => system + "-arm64",
        _ => null,
    };

    /// <summary>
    /// The Node.js programs in the folders of a PATH, then where its installers put it: on macOS apps don't
    /// get the shell's PATH, and on Windows an app that runs already doesn't see a changed one.
    /// </summary>
    internal static IReadOnlyList<string> FindInstalledPrograms(string? path)
    {
        var folders = (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static folder => folder.Trim('"'))
            .Where(Path.IsPathFullyQualified);
        if (OperatingSystem.IsMacOS())
        {
            folders = folders.Concat(["/opt/homebrew/bin", "/usr/local/bin"]);
        }
        else if (OperatingSystem.IsWindows())
        {
            folders = folders.Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"));
        }

        return [.. folders.Select(static folder => Path.Combine(folder, ProgramName)).Where(File.Exists).Distinct()];
    }

    /// <summary>The newest release of a major version in nodejs.org's index.json.</summary>
    internal static Version? NewestOf(int major, string indexJson)
    {
        using var index = JsonDocument.Parse(indexJson);
        return index.RootElement.EnumerateArray()
            .Select(static release => release.TryGetProperty("version", out var version) ? ParseVersion(version.GetString()) : null)
            .Where(version => version?.Major == major)
            .Max();
    }

    /// <summary>The checksum of a file in a SHASUMS256.txt ("&lt;hash&gt;  &lt;name&gt;" per line).</summary>
    internal static string? ChecksumOf(string fileName, string checksums) => checksums
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(static line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        .FirstOrDefault(parts => parts.Length == 2 && parts[1] == fileName)?[0];

    /// <summary>"v24.1.0" as a version; null for a pre-release or anything else.</summary>
    internal static Version? ParseVersion(string? text) =>
        text is ['v', .. var number] && Version.TryParse(number, out var version) && version.Build >= 0 ? version : null;

    private async Task DownloadWithRetriesAsync(int major, Download download)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await InstallNewestAsync(major, olderThan: null, download.Report).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                _log("Warning", $"Downloading Node.js failed (try {attempt + 1} of {RetryDelays.Count + 1}): {ex.Message}");
                if (attempt >= RetryDelays.Count)
                {
                    var reason = ex.Message.TrimEnd('.');
                    throw new NodeSetupException(T($"This plugin runs on Node.js, and DeckHost couldn't download it ({reason}). Check your internet connection and restart the plugin, or install Node.js {major} yourself from nodejs.org."), ex);
                }

                await Task.Delay(RetryDelays[attempt]).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Downloads the newest release of a major version, unless it is <paramref name="olderThan"/> or older.</summary>
    private async Task InstallNewestAsync(int major, Version? olderThan, Action<int> progress)
    {
        if (Platform is not { } platform)
        {
            throw new NodeSetupException(T($"This plugin runs on Node.js, and nodejs.org has no download for this computer. Install Node.js {major} yourself."));
        }

        var version = NewestOf(major, await GetTextAsync(BaseUrl + "index.json").ConfigureAwait(false))
            ?? throw new InvalidDataException($"nodejs.org lists no Node.js {major}.");
        if (olderThan is not null && version <= olderThan)
        {
            RememberCheck(major);
            return;
        }

        var name = $"node-v{version}-{platform}";
        var package = name + (platform.StartsWith("win", StringComparison.Ordinal) ? ".zip" : ".tar.gz");
        var release = $"{BaseUrl}v{version}/";
        var checksum = ChecksumOf(package, await GetTextAsync(release + "SHASUMS256.txt").ConfigureAwait(false))
            ?? throw new InvalidDataException($"nodejs.org lists no checksum for {package}.");

        // In a folder of its own that gets its real name when it is complete.
        var unfinished = Path.Combine(_directory, UnfinishedPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(unfinished);
        try
        {
            _log("Info", $"Downloading Node.js {version} for the plugins that need it ({release}{package}).");
            var packagePath = Path.Combine(unfinished, package);
            var actual = await DownloadFileAsync(release + package, packagePath, progress).ConfigureAwait(false);
            if (!string.Equals(actual, checksum, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"{package} doesn't have the checksum that nodejs.org lists.");
            }

            var program = Path.Combine(unfinished, ProgramName);
            await ExtractAsync(packagePath, name, unfinished).ConfigureAwait(false);
            File.Delete(packagePath);
            if (!await RunsAsync(program, version).ConfigureAwait(false))
            {
                throw new NodeSetupException(T($"This plugin runs on Node.js, but the one DeckHost downloaded doesn't run on this computer. Install Node.js {major} yourself from nodejs.org."));
            }

            var final = Path.Combine(_directory, "v" + version);
            lock (_sync)
            {
                if (Directory.Exists(final))
                {
                    // Left without its program (an antivirus took it): Find didn't count it.
                    Directory.Delete(final, recursive: true);
                }

                Directory.Move(unfinished, final);
            }

            RememberCheck(major);
            _log("Info", $"Node.js {version} is ready in {final}.");
        }
        finally
        {
            TryDelete(unfinished);
        }
    }

    /// <summary>Whether a new program runs. More than one try: a virus scanner, or a process that starts at the same time, may hold it for a moment.</summary>
    private async Task<bool> RunsAsync(string program, Version version)
    {
        const int Tries = 3;
        for (var attempt = 1; ; attempt++)
        {
            if (ReadVersion(program) == version)
            {
                return true;
            }

            if (attempt == Tries)
            {
                return false;
            }

            await Task.Delay(ProbeAgainDelay).ConfigureAwait(false);
        }
    }

    private async Task<string> GetTextAsync(string url)
    {
        using var timeout = new CancellationTokenSource(StallTimeout);
        return await _http.GetStringAsync(new Uri(url), timeout.Token).ConfigureAwait(false);
    }

    /// <summary>Downloads a file and gives its SHA-256.</summary>
    private async Task<string> DownloadFileAsync(string url, string path, Action<int> progress)
    {
        using var stall = new CancellationTokenSource(StallTimeout);
        using var response = await _http.GetAsync(new Uri(url), HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
        await using var target = File.Create(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long done = 0;
        while (true)
        {
            stall.CancelAfter(StallTimeout);
            var read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            done += read;
            if (done > MaxPackageBytes)
            {
                throw new InvalidDataException($"{url} is larger than a Node.js package should be.");
            }

            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
            if (total > 0)
            {
                progress((int)(done * 100 / total.Value));
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Takes the program and the license out of a package; the rest (npm, headers, docs) isn't needed.</summary>
    private static async Task ExtractAsync(string package, string name, string target)
    {
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{name}/node.exe"] = "node.exe",
            [$"{name}/bin/node"] = "node",
            [$"{name}/{LicenseName}"] = LicenseName,
        };
        if (package.EndsWith(".zip", StringComparison.Ordinal))
        {
            using var zip = ZipFile.OpenRead(package);
            foreach (var entry in zip.Entries)
            {
                if (wanted.TryGetValue(entry.FullName, out var file))
                {
                    entry.ExtractToFile(Path.Combine(target, file));
                }
            }
        }
        else
        {
            await using var compressed = File.OpenRead(package);
            await using var unpacked = new GZipStream(compressed, CompressionMode.Decompress);
            await using var tar = new TarReader(unpacked);
            while (await tar.GetNextEntryAsync().ConfigureAwait(false) is { } entry)
            {
                if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && wanted.TryGetValue(entry.Name, out var file))
                {
                    await entry.ExtractToFileAsync(Path.Combine(target, file), overwrite: false).ConfigureAwait(false);
                }
            }
        }

        if (!File.Exists(Path.Combine(target, ProgramName)))
        {
            throw new InvalidDataException($"{Path.GetFileName(package)} has no {ProgramName}.");
        }
    }

    private IEnumerable<NodeProgram> Downloaded()
    {
        if (!Directory.Exists(_directory))
        {
            yield break;
        }

        foreach (var folder in Directory.EnumerateDirectories(_directory, "v*"))
        {
            var program = Path.Combine(folder, ProgramName);
            if (ParseVersion(Path.GetFileName(folder)) is { } version && File.Exists(program))
            {
                yield return new NodeProgram(program, version);
            }
        }
    }

    /// <summary>
    /// Once per run, before a plugin uses one: removes unfinished downloads and the versions that a
    /// newer one of the same major version replaced.
    /// </summary>
    private void Tidy()
    {
        if (_tidied || !Directory.Exists(_directory))
        {
            return;
        }

        _tidied = true;
        var old = Downloaded().ToList().GroupBy(static copy => copy.Version.Major)
            .SelectMany(static copies => copies.OrderByDescending(static copy => copy.Version).Skip(1))
            .Select(static copy => Path.GetDirectoryName(copy.Path)!);
        foreach (var folder in Directory.GetDirectories(_directory, UnfinishedPrefix + "*").Concat(old))
        {
            TryDelete(folder);
        }
    }

    /// <summary>
    /// Now and then, when a plugin starts: gets a newer release (security fixes) in the background. The
    /// plugins that start after it use it; the old one is removed the next time DeckHost starts.
    /// </summary>
    private void LookForUpdate(int major, Version current)
    {
        var lastCheck = File.GetLastWriteTimeUtc(LastCheckPath(major)); // The year 1601 when it isn't there.
        if (DateTime.UtcNow - lastCheck < UpdateInterval || !_lookedForUpdate.Add(major))
        {
            return;
        }

        Update = Task.Run(async () =>
        {
            try
            {
                await InstallNewestAsync(major, current, static _ => { }).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException or NodeSetupException)
            {
                // The one that is there keeps working; the next run of DeckHost tries again.
                _log("Info", $"Couldn't look for a newer Node.js: {ex.Message}");
            }
        });
    }

    /// <summary>The look for a newer version, for tests to wait for.</summary>
    internal Task Update { get; private set; } = Task.CompletedTask;

    private string LastCheckPath(int major) => Path.Combine(_directory, $"{LastCheckName}-{major}");

    private void RememberCheck(int major)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(LastCheckPath(major), string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only means that it looks again sooner.
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still in use: the next start removes it.
        }
    }

    private static Version? RunVersion(string program)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(ProbeTimeout))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return process.ExitCode == 0 && output.Wait(ProbeTimeout) ? ParseVersion(output.Result.Trim()) : null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null;
        }
    }

    private sealed class Download
    {
        private int _percent = -1;

        public Task Task { get; set; } = Task.CompletedTask;

        public event Action<int>? Progressed;

        public void Report(int percent)
        {
            if (percent != _percent)
            {
                _percent = percent;
                Progressed?.Invoke(percent);
            }
        }
    }
}

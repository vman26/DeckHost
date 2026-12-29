using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace DeckHost.App.Platform;

/// <summary>
/// Linux: logind's D-Bus signals. PrepareForSleep says when the computer wakes up, and the session's
/// LockedHint (set by GNOME, KDE and most lock screens) whether it is locked.
/// </summary>
/// <param name="address">The bus logind is on.</param>
/// <param name="warn">Gets a line for the log when logind can't be followed.</param>
internal sealed class LogindSessionEvents(string? address, Action<string> warn) : ISessionEvents
{
    internal const string Service = "org.freedesktop.login1";
    internal const string ManagerPath = "/org/freedesktop/login1";
    internal const string ManagerInterface = "org.freedesktop.login1.Manager";
    internal const string SessionInterface = "org.freedesktop.login1.Session";
    internal const string PropertiesInterface = "org.freedesktop.DBus.Properties";
    internal const string LockedHint = "LockedHint";

    private DBusConnection? _connection;
    private volatile bool _disposed;

    public LogindSessionEvents(Action<string> warn)
        : this(DBusAddress.System, warn)
    {
    }

    public event Action<bool?>? LockReported;

    public event Action? Woke;

    private static string SessionId => Environment.GetEnvironmentVariable("XDG_SESSION_ID") is { Length: > 0 } id ? id : "auto";

    public void Start() => _ = StartAsync();

    /// <summary>Completes once the signals are followed and the lock state now was reported.</summary>
    internal async Task StartAsync()
    {
        if (address is null)
        {
            warn("DeckHost can't see when the computer sleeps or locks: there is no system D-Bus.");
            return;
        }

        try
        {
            var connection = new DBusConnection(address);
            _connection = connection;
            await connection.ConnectAsync().ConfigureAwait(false);
            await connection.WatchSignalAsync(Service, ManagerPath, ManagerInterface, "PrepareForSleep",
                static (message, _) => message.GetBodyReader().ReadBool(), OnPrepareForSleep, ObserverFlags.None, emitOnCapturedContext: false).ConfigureAwait(false);

            var session = await connection.CallMethodAsync(GetSession(connection), static (message, _) => message.GetBodyReader().ReadObjectPathAsString()).ConfigureAwait(false);
            await connection.WatchSignalAsync(Service, session, PropertiesInterface, "PropertiesChanged",
                static (message, _) => ReadLockedHint(message), OnPropertiesChanged, ObserverFlags.None, emitOnCapturedContext: false).ConfigureAwait(false);

            // Read after subscribing, so a lock in between isn't missed.
            var locked = await connection.CallMethodAsync(GetLockedHint(connection, session), static (message, _) => message.GetBodyReader().ReadVariantValue().GetBool()).ConfigureAwait(false);
            LockReported?.Invoke(locked);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or IOException or SocketException or InvalidOperationException)
        {
            if (!_disposed)
            {
                warn($"DeckHost can't see when the computer sleeps or locks: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _connection?.Dispose();
    }

    private void OnPrepareForSleep(Notification<bool> goingToSleep)
    {
        // True before the computer sleeps, false once it is awake again.
        if (goingToSleep is { HasValue: true, Value: false })
        {
            Woke?.Invoke();
        }
    }

    private void OnPropertiesChanged(Notification<bool?> locked)
    {
        if (locked is { HasValue: true, Value: { } value })
        {
            LockReported?.Invoke(value);
        }
    }

    /// <summary>The new LockedHint in a PropertiesChanged signal; null when it is about something else.</summary>
    private static bool? ReadLockedHint(Message message)
    {
        var reader = message.GetBodyReader();
        if (reader.ReadString() != SessionInterface)
        {
            return null;
        }

        return reader.ReadDictionaryOfStringToVariantValue().TryGetValue(LockedHint, out var locked) ? locked.GetBool() : null;
    }

    private static MessageBuffer GetSession(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, ManagerPath, ManagerInterface, "GetSession", "s");
        writer.WriteString(SessionId);
        return writer.CreateMessage();
    }

    private static MessageBuffer GetLockedHint(DBusConnection connection, string session)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, session, PropertiesInterface, "Get", "ss");
        writer.WriteString(SessionInterface);
        writer.WriteString(LockedHint);
        return writer.CreateMessage();
    }
}

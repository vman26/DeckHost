using System.Net.Http;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Contracts.Interfaces;
using DeckHost.Core.Devices;
using DeckHost.Core.Interfaces;
using DeckHost.Core.Models;
using DeckHost.Core.Icons;
using DeckHost.Core.Plugins;
using DeckHost.Core.Profiles;
using DeckHost.Core.State;
using DeckHost.Core.StreamDeck;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NLog.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DeckHost.App;

public partial class App : Application
{
    /// <summary>Switches between the dark, light and system look; everything follows at once.</summary>
    public static void ApplyTheme(string? theme)
    {
        if (Current is { } app)
        {
            app.RequestedThemeVariant = Platform.AppTheme.ToVariant(theme);
        }
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ApplyTheme(Platform.AppSettings.Load().Theme);
        Localization.ViewTexts.Install();
        Views.AccessibleNames.Install();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // An exception nobody catches on the UI thread (a web view that can't start) is reported, not fatal.
            Platform.CrashReporter.InstallDispatcherSafetyNet();

            // macOS: no App Nap. DeckHost mostly runs without a window in front, and macOS would slow it down.
            if (OperatingSystem.IsMacOS())
            {
                Platform.MacNative.KeepResponsive();
            }

            var services = ConfigureServices();
            Ioc.Default.ConfigureServices(services);
            ViewModels.VariableSuggestions.Source = services.GetRequiredService<IDeviceHostService>().Variables;
            var devices = services.GetRequiredService<IDeviceHostService>();
            SystemPluginSet.SoundApps.ControlsOf = deviceId => devices.Devices.FirstOrDefault(device => device.Id == deviceId)?.Controls ?? [];

            var logger = services.GetRequiredService<ILogger<App>>();
            var deviceHostService = services.GetRequiredService<DeviceHostService>();
            var pluginCatalog = services.GetRequiredService<PluginCatalog>();

            // The host's runtime log (shown in the app) also goes to the log files.
            var runtimeLogger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Runtime");
            deviceHostService.RuntimeLogReceived += entry => runtimeLogger.Log(ToLogLevel(entry.Level), "{Message}", entry.Message);

            // Device plugins from packages (the bundled ones and installed ones) join the host as they load and leave
            // before they are disposed (disabled, replaced, uninstalled).
            var livePlugins = services.GetRequiredService<Core.Devices.LiveDevicePlugins>();
            var pendingDevicePlugins = new List<Task>();
            pluginCatalog.DevicePluginLoaded += plugin =>
            {
                livePlugins.Add(plugin);
                lock (pendingDevicePlugins)
                {
                    pendingDevicePlugins.Add(deviceHostService.AddDevicePluginAsync(plugin));
                }
            };
            pluginCatalog.DevicePluginUnloading += plugin =>
            {
                // The host stops using it (and blanks its devices) before the catalog disposes it.
                deviceHostService.RemoveDevicePluginAsync(plugin).Wait(TimeSpan.FromSeconds(5));
                livePlugins.Remove(plugin);
            };

            // Loading starts the Stream Deck plugin processes, so the host's device list must exist first.
            pluginCatalog.Load();

            // The window opens on the last device used: wait until the plugins' devices are listed.
            Task[] devicePluginsAdded;
            lock (pendingDevicePlugins)
            {
                devicePluginsAdded = [.. pendingDevicePlugins];
            }

            Task.WhenAll(devicePluginsAdded).Wait(TimeSpan.FromSeconds(5));

            // The simulator plugin runs only while the Developer option is on.
            ApplyDeviceSimulator(pluginCatalog, Platform.AppSettings.Load().DeviceSimulator);
            deviceHostService.SetApplicationPlugins(pluginCatalog.EnabledApplicationPlugins);

            var mainViewModel = services.GetRequiredService<MainViewModel>();
            var settings = Platform.AppSettings.Load();
            var exiting = false;
            var osShutdown = false;
            AppSettingsViewModel.Changed += changed => settings = changed;

            // DeckHost keeps running in the tray: the device works without the window.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            MainWindow mainWindow = null!;
            mainWindow = CreateMainWindow();
            MainWindow CreateMainWindow()
            {
                var window = new MainWindow { DataContext = mainViewModel, ShowsGuides = true };
                window.RememberLayout(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckHost", "window.json"));
                window.Closing += (_, e) =>
                {
                    if (!ReferenceEquals(window, mainWindow))
                    {
                        // Another window took its place (another language).
                        return;
                    }

                    var outcome = Platform.TrayCloseNotice.Decide(e.CloseReason, exiting, settings);
                    if (outcome == Platform.WindowCloseOutcome.HideToTray)
                    {
                        e.Cancel = true;
                        window.Hide();
                    }
                    else if (outcome == Platform.WindowCloseOutcome.AskFirst)
                    {
                        // The first close to the tray says so once, and lets the user quit instead.
                        e.Cancel = true;
                        window.AskTrayNotice(keepRunning =>
                        {
                            settings = Platform.TrayCloseNotice.Answer(Platform.AppSettings.Load(), keepRunning);
                            try
                            {
                                Platform.AppSettings.Save(settings);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                logger.LogWarning(ex, "Could not remember the tray notice");
                            }

                            if (keepRunning)
                            {
                                window.Hide();
                            }
                            else
                            {
                                ExitApplication();
                            }
                        });
                    }
                    else if (e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown)
                    {
                        exiting = true;
                        osShutdown = e.CloseReason == WindowCloseReason.OSShutdown;
                    }
                };
                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(window, mainWindow))
                    {
                        desktop.Shutdown();
                    }
                };
                return window;
            }

            void ShowMainWindow()
            {
                mainWindow.Show();
                if (mainWindow.WindowState == WindowState.Minimized)
                {
                    mainWindow.WindowState = WindowState.Normal;
                }

                mainWindow.Activate();
            }

            void ExitApplication()
            {
                exiting = true;
                desktop.Shutdown();
            }

            // The safety net's notice, and the way out of safe mode: forget the failures and start again.
            Platform.CrashReporter.Recovered += _ => Avalonia.Threading.Dispatcher.UIThread.Post(mainViewModel.ShowRecoveredNotice);
            mainViewModel.RestartNormallyRequested += RestartApplication;
            void RestartApplication()
            {
                Platform.CrashReporter.Guard?.ClearFailures();
                if (Environment.ProcessPath is { } executable)
                {
                    var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false };
                    start.ArgumentList.Add("--after-exit");
                    start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    System.Diagnostics.Process.Start(start)?.Dispose();
                }

                ExitApplication();
            }

            var updates = services.GetRequiredService<UpdateViewModel>();
            updates.RestartRequested += () =>
            {
                logger.LogInformation("Exiting to install an update; it restarts DeckHost.");
                ExitApplication();
            };

            var setTrayTexts = CreateTrayIcon(
                ShowMainWindow,
                () =>
                {
                    ShowMainWindow();
                    mainWindow.OpenAppSettings();
                },
                ExitApplication,
                updates,
                () =>
                {
                    ShowMainWindow();
                    mainWindow.OpenUpdates();
                });
            ListenForActivation(ShowMainWindow);

            // Another language: only the window is made again, on the page where it was picked. The devices, the plugins
            // and what was edited stay as they are. Posted: the list the language was picked in closes first.
            AppSettingsViewModel.LanguageChanged += () => Dispatcher.UIThread.Post(() =>
            {
                Localization.Languages.Apply();
                Localization.ViewTexts.Install();
                var old = mainWindow;
                old.LetGo();
                mainViewModel.FollowLanguage();
                updates.FollowLanguage();
                services.GetRequiredService<PluginUpdatesViewModel>().FollowLanguage();
                setTrayTexts();
                Views.DesktopDeckWindow.FollowLanguage();

                mainWindow = CreateMainWindow();
                desktop.MainWindow = mainWindow;
                mainWindow.Show();
                mainWindow.OpenAppSettings(SettingsPage.Look);
                old.Close();
            });
            updates.StartAutomaticChecks();
            services.GetRequiredService<PluginUpdatesViewModel>().StartAutomaticChecks();

            if (Program.StartedAtLogin && settings.StartMinimized)
            {
                logger.LogInformation("DeckHost started with Windows; running in the tray.");
            }
            else
            {
                desktop.MainWindow = mainWindow;
            }

            // After a crash: Help and support; on the very first start: the welcome guide.
            var startPagesShown = false;
            mainWindow.Opened += (_, _) =>
            {
                if (!startPagesShown)
                {
                    startPagesShown = true;
                    mainWindow.ShowStartPages();
                    // The settings list the languages, and reading how much of each is translated takes a while the first time.
                    _ = Task.Run(static () => Localization.Languages.All());
                    // Staying up for a while is what makes a run "healthy" (safe mode counts runs that didn't).
                    Avalonia.Threading.DispatcherTimer.RunOnce(() => Platform.CrashReporter.Guard?.MarkHealthy(), Platform.StartupGuard.HealthyAfter);
                }
            };

            logger.LogInformation("DeckHost {Version} started on {OS}.", AppInfo.Version, System.Runtime.InteropServices.RuntimeInformation.OSDescription);
            _ = deviceHostService.StartAsync(CancellationToken.None);
            if (!Platform.SafeMode.IsOn)
            {
                var sharedDevices = services.GetRequiredService<Sharing.SharedDeviceFinder>();
                mainViewModel.SharedDevices = sharedDevices;
                sharedDevices.Start();
            }

            // Workflows that start on a hotkey: the combinations follow the profiles and what the devices show.
            var hotkeys = new Platform.GlobalHotkeys(warning =>
            {
                deviceHostService.AppendLog("Warning", warning);
                Dispatcher.UIThread.Post(() => mainViewModel.StatusMessage = warning);
            });
            hotkeys.Pressed += deviceHostService.FireHotkey;
            deviceHostService.WorkflowHotkeysChanged += () => Dispatcher.UIThread.Post(() => hotkeys.Set(deviceHostService.WorkflowHotkeys));
            hotkeys.Set(deviceHostService.WorkflowHotkeys);

            // The local API, when the user turned it on.
            // Notes when workflows run from the start on; the container disposes it, which saves the times.
            services.GetRequiredService<Platform.WorkflowRuns>();
            var localApi = services.GetRequiredService<Platform.LocalApiService>();
            _ = localApi.StartAsync();
            Assistant.AiAppConnection.NoteProgram(localApi);

            // Locked: the devices go dark (or show the lock background, or stay on). Awake again: Stream Deck plugins reconnect.
            var lockedDeck = new Platform.LockedDeck(deviceHostService.SetLockScreen, settings);
            // Every device is drawn again too: one that lost power while the computer slept may show nothing, or old keys.
            var session = new Platform.SessionWatcher(message => logger.LogWarning("{Message}", message));
            session.LockedChanged += lockedDeck.SetLocked;
            session.Woke += services.GetRequiredService<StreamDeckRuntime>().NotifySystemWake;
            session.Woke += deviceHostService.WakeDevices;
            session.Woke += deviceHostService.RedrawDevices;
            deviceHostService.SetIdleBehavior(settings.IdleBehavior);
            mainViewModel.LockBackground = settings.LockBackground;
            AppSettingsViewModel.Changed += changed =>
            {
                lockedDeck.SetSettings(changed);
                deviceHostService.SetIdleBehavior(changed.IdleBehavior);
                mainViewModel.LockBackground = changed.LockBackground;
            };
            session.Start();

            desktop.Exit += (_, _) =>
            {
                mainWindow.SaveLayout();
                session.Dispose();
                hotkeys.Dispose();
                localApi.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(1));
                Platform.CrashReporter.Guard?.MarkCleanExit();
                mainViewModel.FlushPendingSave();

                // Blanks the device, stops the SDK threads and unloads the native bridge.
                // The host's worker never needs the UI thread, so waiting here cannot deadlock.
                // When Windows is shutting down it won't wait long for us: blank the device quickly.
                deviceHostService.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(osShutdown ? 2 : 5));
                pluginCatalog.Dispose();

                // A downloaded update (Install updates automatically): Velopack applies it once this
                // process has ended, without starting DeckHost again.
                updates.InstallPendingOnExit();
                logger.LogInformation("DeckHost stopped.");
                services.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(osShutdown ? 2 : 5));
                NLog.LogManager.Shutdown();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <returns>Writes its texts again, in the language DeckHost is shown in now.</returns>
    private Action CreateTrayIcon(Action open, Action openSettings, Action exit, UpdateViewModel updates, Action showUpdate)
    {
        var menu = new NativeMenu();
        var openItem = new NativeMenuItem();
        openItem.Click += (_, _) => open();

        // While the window is in the tray, the tray menu announces an update.
        var updateItem = new NativeMenuItem { IsVisible = false };
        updateItem.Click += (_, _) => showUpdate();
        updates.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(UpdateViewModel.IsUpdateAvailable) or nameof(UpdateViewModel.IsSkipped))
            {
                updateItem.Header = T($"Update to DeckHost {updates.Latest?.Version}…");
                updateItem.IsVisible = updates.IsUpdateAvailable && !updates.IsSkipped;
            }
        };
        menu.Items.Add(updateItem);
        var deckItem = new NativeMenuItem();
        deckItem.Click += (_, _) => Views.DesktopDeckWindow.ShowDeck(Ioc.Default.GetRequiredService<IDeviceHostService>());
        var settingsItem = new NativeMenuItem();
        settingsItem.Click += (_, _) => openSettings();
        var exitItem = new NativeMenuItem();
        exitItem.Click += (_, _) => exit();
        menu.Items.Add(openItem);
        menu.Items.Add(deckItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        var tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://DeckHost.App/Assets/deckhost.ico"))),
            ToolTipText = "DeckHost",
            Menu = menu,
        };
        tray.Clicked += (_, _) => open();
        SetTexts();
        TrayIcon.SetIcons(this, [tray]);
        return SetTexts;

        void SetTexts()
        {
            openItem.Header = T("Open DeckHost");
            deckItem.Header = T("Desktop deck");
            settingsItem.Header = T("Settings…");
            exitItem.Header = T("Exit");
            updateItem.Header = T($"Update to DeckHost {updates.Latest?.Version}…");
        }
    }

    /// <summary>A second launch signals this instance to show its window instead of starting again.</summary>
    private static void ListenForActivation(Action show)
    {
        if (Program.ActivateRequested is not { } activate)
        {
            return;
        }

        var thread = new Thread(() =>
        {
            try
            {
                while (activate.WaitOne())
                {
                    Dispatcher.UIThread.Post(show);
                }
            }
            catch (ObjectDisposedException)
            {
            }
        })
        {
            IsBackground = true,
            Name = "DeckHost activation",
        };
        thread.Start();
    }

    /// <summary>
    /// The composition root. Everything is a singleton except the view models of windows that can
    /// be opened more than once. Device plugins are the only place that knows about hardware.
    /// </summary>
    /// <summary>
    /// Whether closing the main window only hides it (DeckHost stays in the tray). Only the user's own
    /// close does: when Windows shuts down or signs out, or the application itself shuts down,
    /// refusing the close made Windows wait for DeckHost ("preventing shutdown").
    /// </summary>
    internal static bool KeepsWindowOnClose(WindowCloseReason reason, bool exiting, bool keepsRunningInTray) =>
        !exiting && keepsRunningInTray && reason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown);

    private static ServiceProvider ConfigureServices()
    {
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckHost");
        var services = new ServiceCollection();

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(LogLevel.Debug);
            builder.AddNLog(Platform.Logging.CreateConfiguration());
        });

        // Devices
        // The generic USB (HID) plugin is a bundled package too; the device creator writes the description files it reads.
        services.AddSingleton<DeckHost.Device.Hid.IHidDescriptionStore>(_ => new DeckHost.Device.Hid.HidDescriptionFiles());
        services.AddSingleton<DeckHost.Device.Hid.IHidDeviceSource, DeckHost.Device.Hid.HidSharpDeviceSource>();
        // Recognizes the ones other people described and shared.
        services.AddSingleton(provider => new Sharing.SharedDeviceFinder(
            provider.GetRequiredService<DeckHost.Device.Hid.IHidDeviceSource>(),
            provider.GetRequiredService<DeckHost.Device.Hid.IHidDescriptionStore>(),
            new Sharing.SharedDeviceCatalog(PluginStore.CreateHttpClient()).LoadAsync,
            static () =>
            {
                var settings = Platform.AppSettings.Load();
                return new Sharing.SharedDeviceChoices(settings.RecognizeSharedDevices, settings.RefusedSharedDevices ?? []);
            },
            static choices => Platform.AppSettings.Save(Platform.AppSettings.Load() with { RecognizeSharedDevices = choices.IsOn, RefusedSharedDevices = [.. choices.Refused] }),
            message => provider.GetRequiredService<ILogger<App>>().LogWarning("{Message}", message)));

        // The Web Deck, Elgato and Ajazz plugins ship as packages under plugins/bundled and are loaded by the plugin catalog,
        // like any installed plugin; what they add is announced to the host (see OnFrameworkInitializationCompleted).
        // Device plugins that are compiled in, plus the ones loaded from packages as they come and go:
        services.AddSingleton(provider => new Core.Devices.LiveDevicePlugins(provider.GetServices<IDevicePlugin>()));

        // Devices of OpenAction device plugins (OpenDeck's Mirabox, Ajazz, ... plugins): the runtime
        // runs the plugin, this turns the devices it registers into DeckHost devices.
        services.AddSingleton(provider => new OpenActionDevicePlugin(provider.GetRequiredService<StreamDeckRuntime>(), Path.Combine(appData, "devices")));
        services.AddSingleton<IDevicePlugin>(provider => provider.GetRequiredService<OpenActionDevicePlugin>());

        // The device simulator (DeckHost --simulator) connects here and can be any model the other
        // device plugins describe; they are asked when a simulator connects, not now. Only listens
        // with DeckHost settings → Developer → Device simulator on.
        // The device simulator is a bundled package as well (DeckHost settings → Developer turns it on: ApplyDeviceSimulator).

        // Runtime
        services.AddSingleton<VariableStore>();
        services.AddSingleton<IVariableStore>(provider => provider.GetRequiredService<VariableStore>());
        services.AddSingleton(provider => new DeviceHostService(
            provider.GetServices<IDevicePlugin>(),
            [],
            provider.GetRequiredService<IVariableStore>(),
            new DeviceRoster(Path.Combine(appData, "devices", "roster.json"))));
        services.AddSingleton<IDeviceHostService>(provider => provider.GetRequiredService<DeviceHostService>());

        // Plugins: Stream Deck SDK plugins run in their own processes via this runtime.
        services.AddSingleton(provider =>
        {
            var logger = provider.GetRequiredService<ILogger<StreamDeckRuntime>>();
            var runtime = new StreamDeckRuntime(
                Path.Combine(appData, "streamdeck"),
                Path.Combine(Platform.Logging.LogDirectory, "plugins"),
                (level, message) =>
                {
                    // Shown in the app's runtime log (which also writes to the log file).
                    if (provider.GetService<DeviceHostService>() is { } host)
                    {
                        host.AppendLog(level, message);
                    }
                    else
                    {
                        logger.Log(ToLogLevel(level), "{Message}", message);
                    }
                });
            // JavaScript plugins need Node.js: the user's own, else one from nodejs.org.
            runtime.Node = new NodeRuntime(PluginStore.CreateHttpClient(), log: (level, message) => logger.Log(ToLogLevel(level), "{Message}", message));
            runtime.DevicesProvider = () => provider.GetRequiredService<IDeviceHostService>().Devices;
            if (Platform.WebView2PluginHost.IsSupported && Platform.WebViewSupport.IsAvailable)
            {
                // HTML-based Stream Deck plugins run in hidden WebView2 pages.
                runtime.HtmlPluginHost = new Platform.WebView2PluginHost();
            }

            return runtime;
        });
        services.AddSingleton<IPluginStateTransfer>(provider => provider.GetRequiredService<StreamDeckRuntime>());
        services.AddSingleton(provider =>
        {
            var catalog = new PluginCatalog(
                PluginCatalog.DefaultRootDirectory,
                provider.GetServices<IDevicePlugin>(),
                SystemPluginSet.Create(),
                SystemPluginSet.RequiredPluginIds,
                provider.GetRequiredService<StreamDeckRuntime>())
            {
                // Safe mode: only the built-in plugins, so whatever crashed DeckHost can't run again.
                LoadsExtraPlugins = !Platform.SafeMode.IsOn,

                // The device plugins that ship with DeckHost: loaded even in safe mode (the devices need them).
                BundledDirectory = Path.Combine(AppContext.BaseDirectory, "plugins", "bundled"),
            };

            // DeckHost plugins run in their own process (this program with --plugin-host), unless
            // the user moved one inside DeckHost on the Plugins page.
            if (Environment.ProcessPath is { } executable && !executable.EndsWith("dotnet", StringComparison.OrdinalIgnoreCase) && !executable.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                catalog.ProcessLauncher = new DeckHost.Core.Plugins.Isolation.SelfPluginLauncher(executable);
            }

            var pluginLogger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Plugins");
            catalog.PluginLog = (level, message) => pluginLogger.Log(level switch
            {
                "Error" => LogLevel.Error,
                "Warning" => LogLevel.Warning,
                _ => LogLevel.Information,
            }, "{Message}", message);
            return catalog;
        });

        // Icons: installed packs, and Iconify for searching open-source icon sets online.
        services.AddSingleton(_ => new IconLibrary(IconLibrary.DefaultRootDirectory));
        services.AddSingleton(_ =>
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"DeckHost/{AppInfo.Version.Split('+')[0]}");
            return new IconifyClient(http);
        });

        // Profiles and view models
        services.AddSingleton(_ => ProfileStore.CreateDefault());
        services.AddSingleton(provider => new MainViewModel(
            provider.GetRequiredService<IDeviceHostService>(),
            provider.GetRequiredService<PluginCatalog>(),
            provider.GetRequiredService<ProfileStore>(),
            provider.GetRequiredService<IPluginStateTransfer>())
        {
            IconLibrary = provider.GetRequiredService<IconLibrary>(),
        });
        services.AddSingleton(provider => new Platform.WorkflowRuns(provider.GetRequiredService<IDeviceHostService>(), Path.Combine(Path.GetDirectoryName(Core.Api.LocalApiSettings.DefaultPath)!, "workflow-runs.json")));
        services.AddSingleton(provider => new Platform.LocalApiService(
            provider.GetRequiredService<IDeviceHostService>(),
            provider.GetRequiredService<MainViewModel>(),
            Core.Api.LocalApiSettings.DefaultPath,
            AppInfo.Version,
            provider.GetRequiredService<Core.Api.ApiIcons>()));
        services.AddSingleton(provider => new Core.Api.ApiIcons(provider.GetRequiredService<IconLibrary>(), provider.GetRequiredService<IconifyClient>()));
        services.AddSingleton(provider => new AssistantViewModel(provider.GetRequiredService<IDeviceHostService>(), provider.GetRequiredService<MainViewModel>(), provider.GetRequiredService<Platform.LocalApiService>(), provider.GetRequiredService<Core.Api.ApiIcons>()));
        services.AddSingleton(provider => new Core.Firmware.FirmwareService(provider.GetRequiredService<Core.Devices.LiveDevicePlugins>(), provider.GetRequiredService<IDeviceHostService>()));
        services.AddSingleton(provider => new DeviceSettingsService(provider.GetRequiredService<Core.Devices.LiveDevicePlugins>(), () => provider.GetRequiredService<MainViewModel>(), provider.GetRequiredService<Core.Firmware.FirmwareService>()));
        services.AddSingleton(provider =>
        {
            // The user's store sources can change while DeckHost runs: read them for every check.
            var store = new PluginStore(PluginStore.CreateHttpClient());
            var updater = new PluginUpdater(provider.GetRequiredService<PluginCatalog>(), store, Path.Combine(Path.GetTempPath(), "DeckHost", "downloads"));
            return new PluginUpdatesViewModel(
                () =>
                {
                    store.DeckHostCatalogUrls = PluginStoreViewModel.LoadCatalogUrls();
                    return updater.CheckAsync();
                },
                (update, progress) => updater.InstallAsync(update, progress),
                Platform.AppSettings.Load,
                Platform.AppSettings.Save);
        });
        services.AddTransient(provider => new PluginManagerViewModel(
            provider.GetRequiredService<PluginCatalog>(),
            provider.GetRequiredService<IDeviceHostService>(),
            provider.GetRequiredService<DeviceSettingsService>(),
            provider.GetRequiredService<PluginUpdatesViewModel>(),
            provider.GetRequiredService<MainViewModel>()));
        services.AddTransient(provider => new ProfileManagerViewModel(provider.GetRequiredService<MainViewModel>(), provider.GetService<VariableStore>()));

        // Updates: GitHub releases of DeckHost.
        services.AddSingleton(_ => new UpdateViewModel(
            new Core.Updates.UpdateChecker(Core.Updates.UpdateChecker.CreateHttpClient(), AppInfo.UpdateRepository),
            AppInfo.Version,
            Platform.AppSettings.Load,
            Platform.AppSettings.Save,
            new Platform.AppUpdater()));

        return services.BuildServiceProvider();
    }

    /// <summary>The id of the bundled device simulator plugin.</summary>
    internal const string DeviceSimulatorPluginId = "deckhost.device.simulator";

    /// <summary>
    /// DeckHost settings → Developer → Device simulator: turns the bundled simulator plugin on or off in the catalog. Off also
    /// removes an endpoint file a DeckHost that didn't close cleanly left, so simulator windows don't try a dead port.
    /// Call it off the UI thread once the window runs (the catalog can take a moment).
    /// </summary>
    internal static void ApplyDeviceSimulator(PluginCatalog catalog, bool enabled)
    {
        var entry = catalog.Entries.FirstOrDefault(static entry => string.Equals(entry.Id, DeviceSimulatorPluginId, StringComparison.OrdinalIgnoreCase));
        if (entry is not null && entry.IsEnabled != enabled)
        {
            try
            {
                catalog.SetEnabled(DeviceSimulatorPluginId, enabled);
            }
            catch (PluginException)
            {
                // Shown on the Plugins page.
            }
        }

        if (!enabled)
        {
            try
            {
                File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckHost", DeckHost.Device.Simulator.SimulatorWire.EndpointFileName));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static LogLevel ToLogLevel(string level) => level switch
    {
        "Debug" => LogLevel.Debug,
        "Warning" => LogLevel.Warning,
        "Error" => LogLevel.Error,
        _ => LogLevel.Information,
    };
}

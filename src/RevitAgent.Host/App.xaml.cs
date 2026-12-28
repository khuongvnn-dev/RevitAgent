namespace RevitAgent.Host
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Windows;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Hosting;
    using RevitAgent.Core;
    using RevitAgent.Core.Audit;
    using RevitAgent.Core.Composition;
    using RevitAgent.Core.Mcp;
    using RevitAgent.Core.Policy;
    using RevitAgent.Core.Report;
    using RevitAgent.Core.Config;
    using RevitAgent.Host.Services;
    using RevitAgent.Host.ViewModels;

    /// <summary>
    /// Interaction logic for App.xaml
    /// Configures Microsoft.Extensions.Hosting Generic Host and Dependency Injection Container.
    /// </summary>
    public partial class App : Application
    {
        private static readonly AgentPaths Paths;

        /// <summary>
        /// Stands from the beginning of a start until the first look for a newer release is over: a release that dies before that
        /// would never be replaced by a better one. Found at the next start, it says that this happened.
        /// </summary>
        private static readonly string StartMarker;

        private readonly bool _startedByShim = IsStartedByShim(Environment.GetCommandLineArgs());
        private readonly Mutex _working;
        private readonly Mutex _singleInstance;
        private readonly bool _isFirst;
        private IHost? _host;

        static App()
        {
            // Before anything else, HostInstance above all: they take the data folder from the environment, and so does what this program starts.
            if (AgentPaths.HomeIn(Environment.GetCommandLineArgs()) is { } home)
            {
                Environment.SetEnvironmentVariable("REVITAGENT_HOME", home);
            }

            Paths = new AgentPaths();
            StartMarker = Path.Combine(Paths.Root, "starting");
        }

        public App()
        {
            // Velopack install/uninstall/update hooks must run first; they may exit the process.
            // They also apply a release that is downloaded but not applied yet (Windows was shut down with the dashboard open).
            // The updater stops every process in the install folder, so not when that would cut off somebody at work there, or the
            // Shim that started this dashboard for an AI client.
            Velopack.VelopackApp.Build()
                .SetAutoApplyOnStartup(!_startedByShim && !HostInstance.IsRunning(HostInstance.WorkName))
                .Run();
            _working = new Mutex(false, HostInstance.WorkName);

            RegisterGlobalExceptionHandlers();

            // One dashboard per user session: a second start (e.g. by the Shim) just exits.
            _singleInstance = new Mutex(true, HostInstance.MutexName, out _isFirst);
            if (_isFirst)
            {
                // The updater would stop the Shim that started this program for an AI client, so not then.
                if (!_startedByShim && File.Exists(StartMarker) && new AppUpdateService(new AuditLog(Paths)).Rescue(TellAboutDownload))
                {
                    MarkStart(underWay: false); // when the updater cannot replace the files, it opens this version again
                    Environment.Exit(0);
                }

                MarkStart(underWay: true);
            }
        }

        /// <summary>Beside the download, which goes on when the message is closed.</summary>
        private static void TellAboutDownload(string version)
        {
            try
            {
                var text = string.Format(Texts().GetString("Str_RescueFmt"), ProgramInfo.Readable(version));
                Task.Run(() => MessageBox.Show(text, "RevitAgent", MessageBoxButton.OK, MessageBoxImage.Information));
            }
            catch (Exception)
            {
                // The texts can be what is broken in this version; the download matters more.
            }
        }

        /// <summary>For the messages that come before the settings are read.</summary>
        private static LocalizationService Texts()
        {
            var texts = new LocalizationService();
            texts.SetLanguage(AppConfig.DefaultLanguage);
            return texts;
        }

        private static void MarkStart(bool underWay)
        {
            try
            {
                if (underWay)
                {
                    Directory.CreateDirectory(Paths.Root);
                    File.WriteAllText(StartMarker, ProgramInfo.FullVersion);
                }
                else
                {
                    File.Delete(StartMarker);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The mark only decides whether the next start looks for a newer release first.
            }
        }

        private void RegisterGlobalExceptionHandlers()
        {
            DispatcherUnhandledException += (_, args) =>
            {
                LogUnhandled("Dispatcher", args.Exception);
                // Keep the dashboard alive for ordinary errors; only out-of-memory style failures are fatal.
                args.Handled = args.Exception is not (OutOfMemoryException or StackOverflowException or AccessViolationException);
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                LogUnhandled("AppDomain" + (args.IsTerminating ? " (terminating)" : string.Empty), args.ExceptionObject as Exception);
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                LogUnhandled("Task", args.Exception);
                args.SetObserved();
            };
        }

        private void LogUnhandled(string source, Exception? ex)
        {
            try
            {
                LogFiles.Write(Paths, "gateway", $"Unhandled exception ({source})", ex); // the services may not be there yet, or no longer
                _host?.Services.GetService<IAuditLogService>()?.AddLog("Error", "UnhandledException", $"{source}: {ex?.GetType().Name}: {ex?.Message}");
            }
            catch (Exception)
            {
                // Logging must never throw from an exception handler.
            }
        }

        public static void ConfigureAppServices(IServiceCollection services, AgentPaths? paths = null)
        {
            // Localization & Theme Services
            services.AddSingleton<ILocalizationService, LocalizationService>();
            services.AddSingleton<IThemeService, ThemeService>();

            // RevitAgent gateway (tools, MCP server, audit, policy) from RevitAgent.Core
            services.AddRevitAgentGateway(paths);

            // Core Infrastructure & Application Services
            services.AddSingleton<IEncryptedConfigService>(sp => new EncryptedConfigService(new EncryptedConfigManager(sp.GetRequiredService<AgentPaths>())));
            services.AddSingleton<IAuditLogService, AuditLogService>();
            services.AddSingleton<IHostIpcService, HostIpcService>();
            services.AddSingleton<INotificationService, NotificationService>();
            services.AddSingleton<AppUpdateService>();
            services.AddSingleton<ProblemReport>();
            services.AddSingleton<ActivityTracker>();
            services.AddSingleton<RevitAgent.Core.Tools.IToolCallObserver>(sp => sp.GetRequiredService<ActivityTracker>());

            // ViewModels
            services.AddSingleton<ActivityLogViewModel>();
            services.AddSingleton<SettingsViewModel>();
            services.AddSingleton<DashboardViewModel>();
            services.AddSingleton<NowViewModel>();
            services.AddSingleton<SafetyLevelViewModel>();
            services.AddSingleton<AddinAllowlistViewModel>();
            services.AddSingleton<RunHistoryViewModel>();
            services.AddSingleton<ScenarioRunnerViewModel>();
            services.AddSingleton<ReportViewModel>();
            services.AddSingleton<AboutViewModel>();
            services.AddSingleton<MainViewModel>();

            // Views
            services.AddSingleton<MainWindow>();
        }

        private static bool IsStartedByShim(string[] args) =>
            Array.Exists(args, a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        protected override async void OnStartup(StartupEventArgs e)
        {
            if (!_isFirst)
            {
                Shutdown(0);
                return;
            }

            base.OnStartup(e);
            AppConfig config;
            try
            {
                _host = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
                    .ConfigureServices((context, services) => ConfigureAppServices(services))
                    .Build();
                LogFiles.Write(Paths, "gateway", ProgramInfo.Describe());
                await _host.StartAsync();
                config = ShowWindow(_host.Services);
            }
            catch (Exception ex)
            {
                // Not left to the handler above: it would keep a program without a window, which holds the mutex.
                LogFiles.Write(Paths, "gateway", "The dashboard could not start", ex);
                try
                {
                    OfferReport(ex);
                }
                finally
                {
                    Shutdown(1);
                }

                return;
            }

            await StartServicesAsync(_host.Services, config);
        }

        /// <summary>The settings, or the defaults with a closed AI gate when the file cannot be read.</summary>
        internal static AppConfig LoadConfig(IEncryptedConfigService configService, AuditLog? gatewayLog, IAuditLogService? log)
        {
            try
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        return configService.LoadConfig();
                    }
                    catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException)
                    {
                        Thread.Sleep(200); // a backup or a virus scanner may hold it for a moment
                    }
                }
            }
            catch (Exception ex)
            {
                // A damaged file, or one written by another user/machine (DPAPI), must not stop the app from starting:
                // keep it aside for inspection and continue with defaults. The defaults allow everything, so the AI gate stays closed
                // until the owner opens it; saved, because the next start finds no file and would open it.
                var moved = new EncryptedConfigManager(configService.ConfigFilePath).QuarantineConfigFile();
                gatewayLog?.Diagnostic(
                    $"Configuration file '{configService.ConfigFilePath}' could not be read; " +
                    (moved is null ? "continuing with defaults" : $"moved to '{moved}' and continuing with defaults") + " and a closed AI gate.", ex);
                log?.AddLog("Config", "ConfigReset",
                    (moved is null ? "Configuration unreadable; defaults used" : $"Configuration unreadable; saved aside as {System.IO.Path.GetFileName(moved)}; defaults used") + "; the AI gate is closed.");
                var config = configService.CurrentConfig;
                config.GateClosed = true;
                config.GatewayMaxPermission = nameof(RevitAgent.Core.Tools.ToolPermission.Read); // the owner's ceiling is unknown: opening the gate must not give more than reading
                if (moved is not null)
                {
                    configService.SaveConfig(config);
                }

                return config;
            }
        }

        private AppConfig ShowWindow(IServiceProvider services)
        {
            // Initialize Localization and Theme from DPAPI encrypted config
            var configService = services.GetRequiredService<IEncryptedConfigService>();
            var localizationService = services.GetRequiredService<ILocalizationService>();
            var themeService = services.GetRequiredService<IThemeService>();
            var config = LoadConfig(configService, services.GetService<AuditLog>(), services.GetService<IAuditLogService>());

            localizationService.SetLanguage(config.Language);

            // Questions sent to the owner's phone use the dashboard language.
            var ownerLanguage = services.GetRequiredService<RevitAgent.Core.Notify.OwnerLanguage>();
            ownerLanguage.Culture = localizationService.CurrentLanguage;
            localizationService.LanguageChanged += culture => ownerLanguage.Culture = culture;

            themeService.SetThemeMode(config.ThemeMode);

            // Gateway policy chosen in Settings (max permission, sandbox enforcement) governs every MCP client from the first call.
            GatewayPolicySettings.Apply(config, services.GetRequiredService<GatewayPolicy>());

            // Revit.exe files the owner pointed at (Settings, Revit and Bridge) count as installed everywhere.
            var revitList = services.GetRequiredService<RevitAgent.Core.Revit.RevitListStore>();
            RevitAgent.Core.Revit.RevitInstallations.ExtraExecutables = () => revitList.Load().Executables;

            var mainWindow = services.GetRequiredService<MainWindow>();
            if (_startedByShim)
            {
                // Started on demand by RevitAgent.Shim for an AI client: stay out of the user's way.
                mainWindow.WindowState = WindowState.Minimized;
            }

            mainWindow.Show();
            return config;
        }

        private static async Task StartServicesAsync(IServiceProvider services, AppConfig config)
        {
            _ = Task.Run(() => LogFiles.DeleteOld(Paths, DateTime.UtcNow));

            // Look for a newer release in the background; OnExit applies it. First, so that it runs whatever fails below.
            var configService = services.GetRequiredService<IEncryptedConfigService>();
            var updates = services.GetRequiredService<AppUpdateService>();
            updates.StatusChanged += () =>
            {
                if (updates.Status.State is not (UpdateState.Checking or UpdateState.Downloading))
                {
                    MarkStart(underWay: false);
                }
            };
            _ = updates.KeepUpToDateAsync(() => configService.CurrentConfig.EarlyAccess);

            // Start the nightly schedule service if configured
            services.GetService<RevitAgent.Core.Schedule.ScheduleService>()?.Start();

            // The MCP gateway is up whenever the dashboard runs ("just turn the tool on"), unless the owner closed the gate.
            var ipc = services.GetRequiredService<IHostIpcService>();
            if (!ipc.IsRunning && !config.GateClosed)
            {
                await ipc.StartServerAsync(config.IpcPipeName);
            }

            // Start Revit watchdog for gateway-launched Revit processes
            services.GetService<RevitAgent.Core.Revit.RevitWatchdog>()?.Start();
        }

        /// <summary>The window is not there to report from, so this message does it. An AI client's start stays silent.</summary>
        private void OfferReport(Exception problem)
        {
            if (_startedByShim)
            {
                return;
            }

            if (MessageBox.Show(string.Format(Texts().GetString("Str_StartFailedFmt"), problem.Message), "RevitAgent", MessageBoxButton.YesNo, MessageBoxImage.Error) == MessageBoxResult.Yes)
            {
                try
                {
                    ReportResult.ShowInFolder(new ProblemReport(Paths).Create(new ReportRequest("The dashboard does not start.", FailedRun: false)).File);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "RevitAgent", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_isFirst && e.ApplicationExitCode == 0)
            {
                MarkStart(underWay: false);
            }

            // Before the services (and the audit log) are disposed; the updater waits for this process to end.
            _working.Dispose();
            _host?.Services.GetService<AppUpdateService>()?.ApplyOnExit();

            try
            {
                _host?.Services.GetService<RevitAgent.Core.Revit.RevitWatchdog>()?.Stop();
            }
            catch (Exception)
            {
            }

            try
            {
                _host?.Services.GetService<RevitAgent.Core.Schedule.ScheduleService>()?.Stop();
            }
            catch (Exception)
            {
            }

            // Must be synchronous: an 'async void' OnExit never resumes once the dispatcher has shut down,
            // and the Generic Host's console lifetime then blocks process exit forever (seen 2026-11-20).
            // Several singletons (gateway pipe listener, IPC service) are IAsyncDisposable only, so dispose async.
            try
            {
                Task.Run(async () =>
                {
                    if (_host is { } host)
                    {
                        await host.StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                        await ((IAsyncDisposable)host).DisposeAsync().ConfigureAwait(false);
                    }
                }).Wait(TimeSpan.FromSeconds(10));
            }
            catch (Exception)
            {
                // Exiting anyway; nothing useful to report to a closing UI.
            }

            _singleInstance.Dispose();
            base.OnExit(e);
        }
    }
}

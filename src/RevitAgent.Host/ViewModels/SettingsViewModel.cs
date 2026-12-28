namespace RevitAgent.Host.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.ComponentModel;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using RevitAgent.Core;
    using RevitAgent.Core.Mcp;
    using RevitAgent.Core.Notify;
    using RevitAgent.Core.Policy;
    using RevitAgent.Core.RunStore;
    using RevitAgent.Core.Tools;
    using RevitAgent.Core.Config;
    using RevitAgent.Host.Services;

    public partial class SettingsViewModel : ObservableObject
    {
        private readonly IEncryptedConfigService _configService;
        private readonly GatewayPolicy _policy;
        private readonly AgentPaths _paths;
        private readonly IAuditLogService _auditLogService;
        private readonly ILocalizationService _localizationService;
        private readonly IThemeService? _themeService;
        private readonly INotificationService? _notificationService;
        private readonly TelegramConfigStore _telegramConfigStore;
        private readonly TelegramClient _telegramClient;

        [ObservableProperty]
        private string _selectedLanguage = LocalizationService.CultureVietnamese;

        [ObservableProperty]
        private string _selectedThemeMode = ThemeService.ModeSystem;

        [ObservableProperty]
        private string _ipcPipeName = HostInstance.PipeName;

        /// <summary>Read, Interact, Write or Admin: the highest tool permission AI clients may use.</summary>
        [ObservableProperty]
        private string _selectedMaxPermission = nameof(ToolPermission.Admin);

        [ObservableProperty]
        private bool _enforceSandbox = true;

        /// <summary>Folders of .rfa files and .rvt files, separated by semicolons, that the AI looks through for families.</summary>
        [ObservableProperty]
        private string _familyPlaces = string.Empty;

        [ObservableProperty]
        private bool _allowOnlineFamilies;

        /// <summary>Comma-separated process names (besides Revit) that ui_* input may reach. Empty = Revit only.</summary>
        [ObservableProperty]
        private string _allowedInputProcesses = string.Empty;

        /// <summary>The data folder; empty while an older setup uses two folders of its own.</summary>
        [ObservableProperty]
        private string _dataFolder = string.Empty;

        [ObservableProperty]
        private string _telegramBotToken = string.Empty;

        [ObservableProperty]
        private long _telegramChatId;

        /// <summary>What is typed in the chat id field (empty = none).</summary>
        [ObservableProperty]
        private string _telegramChatIdText = string.Empty;

        [ObservableProperty]
        private int _telegramTimeoutMinutes = DefaultTelegramMinutes;

        [ObservableProperty]
        private string _telegramTimeoutText = DefaultTelegramMinutes.ToString(CultureInfo.InvariantCulture);

        [ObservableProperty]
        private bool _telegramEnabled;

        [ObservableProperty]
        private string _telegramTestStatus = string.Empty;

        [ObservableProperty]
        private bool _isTelegramTestSuccess = true;

        /// <summary>The number of settings that differ from what is saved; the save bar shows while it is not 0.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasChanges))]
        [NotifyPropertyChangedFor(nameof(ChangesText))]
        private int _changeCount;

        /// <summary>Why the settings cannot be saved, or empty.</summary>
        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(SaveConfigCommand))]
        private string _problem = string.Empty;

        [ObservableProperty]
        private bool _isConfigStatusSuccess = true;

        public bool HasChanges => ChangeCount > 0;

        public string ChangesText => string.Format(CultureInfo.CurrentCulture, _localizationService.GetString("Str_ChangesFmt"), ChangeCount);

        /// <summary>The pipe name changed: the gateway has to listen on the new one.</summary>
        public event Action<string>? PipeNameChanged;

        private const int DefaultTelegramMinutes = 30;
        private const int MaxTelegramMinutes = 240; // the longest human_ask may wait

        /// <summary>The settings behind the save bar. Theme and language apply and save at once and are not among them.</summary>
        private static readonly string[] Tracked =
        {
            nameof(TelegramEnabled), nameof(TelegramBotToken), nameof(TelegramChatIdText), nameof(TelegramTimeoutText),
            nameof(SelectedMaxPermission), nameof(EnforceSandbox), nameof(AllowedInputProcesses), nameof(FamilyPlaces), nameof(AllowOnlineFamilies),
            nameof(DataFolder), nameof(IpcPipeName),
        };

        private string[]? _saved;

        /// <summary>The data folder box as it was loaded: the folders are only changed when the box was.</summary>
        private string _savedDataFolder = string.Empty;

        private (string Scenarios, string Runs)? _separateFolders;

        /// <summary>The line under "Data folder".</summary>
        public string DataFolderMore => _separateFolders is { } two
            ? string.Format(CultureInfo.CurrentCulture, _localizationService.GetString("Str_DataFolderTwo"), two.Scenarios, two.Runs)
            : _localizationService.GetString("Str_DataFolderMore");

        public SettingsViewModel(
            IEncryptedConfigService configService,
            GatewayPolicy policy,
            AgentPaths paths,
            IAuditLogService auditLogService,
            ILocalizationService? localizationService = null,
            IThemeService? themeService = null,
            INotificationService? notificationService = null,
            TelegramConfigStore? telegramConfigStore = null,
            TelegramClient? telegramClient = null)
        {
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));
            _policy = policy ?? throw new ArgumentNullException(nameof(policy));
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
            _auditLogService = auditLogService ?? throw new ArgumentNullException(nameof(auditLogService));
            _localizationService = localizationService ?? new LocalizationService();
            _themeService = themeService;
            _notificationService = notificationService;
            _telegramConfigStore = telegramConfigStore ?? new TelegramConfigStore(paths);
            _telegramClient = telegramClient ?? new TelegramClient();
            _localizationService.LanguageChanged += _ =>
            {
                OnPropertyChanged(nameof(ChangesText));
                OnPropertyChanged(nameof(DataFolderMore));
                Check();
            };

            LoadConfigFromService();
        }

        protected override void OnPropertyChanged(PropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (_saved is not null && Array.IndexOf(Tracked, e.PropertyName) >= 0)
            {
                CountChanges();
            }
        }

        private string[] CurrentValues() => new[]
        {
            TelegramEnabled.ToString(), TelegramBotToken, TelegramChatIdText.Trim(), TelegramTimeoutText.Trim(),
            SelectedMaxPermission, EnforceSandbox.ToString(), AllowedInputProcesses.Trim(), FamilyPlaces.Trim(), AllowOnlineFamilies.ToString(),
            DataFolder.Trim(), IpcPipeName.Trim(),
        };

        private void CountChanges()
        {
            ChangeCount = CurrentValues().Zip(_saved!, (now, before) => now != before).Count(changed => changed);
            Check();
        }

        private void Check()
        {
            var chat = TelegramChatIdText.Trim();
            var minutes = TelegramTimeoutText.Trim();
            Problem = chat.Length > 0 && !long.TryParse(chat, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) ? _localizationService.GetString("Str_ErrChatId")
                : !int.TryParse(minutes, NumberStyles.None, CultureInfo.InvariantCulture, out var m) || m is < 1 or > MaxTelegramMinutes ? _localizationService.GetString("Str_ErrMinutes")
                : string.Empty;
        }

        partial void OnTelegramChatIdTextChanged(string value) =>
            TelegramChatId = long.TryParse(value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id) ? id : 0;

        partial void OnTelegramChatIdChanged(long value)
        {
            if (!long.TryParse(TelegramChatIdText.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var typed) || typed != value)
            {
                if (value != 0)
                {
                    TelegramChatIdText = value.ToString(CultureInfo.InvariantCulture);
                }
            }
        }

        partial void OnTelegramTimeoutTextChanged(string value)
        {
            if (int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes > 0)
            {
                TelegramTimeoutMinutes = minutes;
            }
        }

        partial void OnTelegramTimeoutMinutesChanged(int value)
        {
            if (TelegramTimeoutText.Trim() != value.ToString(CultureInfo.InvariantCulture))
            {
                TelegramTimeoutText = value.ToString(CultureInfo.InvariantCulture);
            }
        }

        partial void OnSelectedThemeModeChanged(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (_themeService != null && _themeService.ThemeMode != value)
            {
                _themeService.SetThemeMode(value);
                SaveThemeToConfig(value);
            }
        }

        private void SaveThemeToConfig(string mode)
        {
            try
            {
                var cfg = _configService.CurrentConfig ?? _configService.LoadConfig();
                cfg.ThemeMode = mode;
                _configService.SaveConfig(cfg);
                _auditLogService.AddLog("CONFIG", "Theme Changed", $"Theme mode changed to {mode} and saved to DPAPI.");
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("ERROR", "Save Theme Failed", ex.Message);
            }
        }

        partial void OnSelectedLanguageChanged(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;

            string normalized = value.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase)
                ? LocalizationService.CultureEnglish
                : LocalizationService.CultureVietnamese;

            if (_localizationService.CurrentLanguage != normalized)
            {
                _localizationService.SetLanguage(normalized);
                SaveLanguageToConfig(normalized);
            }
        }

        private void SaveLanguageToConfig(string lang)
        {
            try
            {
                var cfg = _configService.CurrentConfig ?? _configService.LoadConfig();
                cfg.Language = lang;
                _configService.SaveConfig(cfg);
                _auditLogService.AddLog("CONFIG", "Language Changed", $"Language changed to {lang} and saved to DPAPI.");
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("ERROR", "Save Language Failed", ex.Message);
            }
        }

        public void LoadConfigFromService()
        {
            try
            {
                var cfg = _configService.LoadConfig();

                SelectedLanguage = string.IsNullOrWhiteSpace(cfg.Language)
                    ? LocalizationService.CultureVietnamese
                    : cfg.Language;

                SelectedThemeMode = string.IsNullOrWhiteSpace(cfg.ThemeMode)
                    ? ThemeService.ModeSystem
                    : cfg.ThemeMode;

                _localizationService.SetLanguage(SelectedLanguage);
                _themeService?.SetThemeMode(SelectedThemeMode);

                IpcPipeName = string.IsNullOrWhiteSpace(cfg.IpcPipeName) ? HostInstance.PipeName : cfg.IpcPipeName;
                SelectedMaxPermission = GatewayPolicySettings.ParsePermission(cfg.GatewayMaxPermission).ToString();
                EnforceSandbox = cfg.GatewayEnforceSandbox;
                AllowedInputProcesses = string.Join(", ", GatewayPolicySettings.CleanProcessNames(cfg.GatewayAllowedInputProcesses));
                FamilyPlaces = string.Join("; ", cfg.GatewayFamilyPlaces);
                AllowOnlineFamilies = cfg.GatewayAllowOnlineFamilies;
                ReadDataFolder();
                GatewayPolicySettings.Apply(cfg, _policy);

                var tg = _telegramConfigStore.Load();
                TelegramBotToken = tg.BotToken ?? string.Empty;
                TelegramChatIdText = tg.ChatId == 0 ? string.Empty : tg.ChatId.ToString(CultureInfo.InvariantCulture);
                TelegramTimeoutText = (tg.AskTimeoutMinutes > 0 ? tg.AskTimeoutMinutes : DefaultTelegramMinutes).ToString(CultureInfo.InvariantCulture);
                TelegramEnabled = tg.Enabled;
                TelegramTestStatus = string.Empty;

                IsConfigStatusSuccess = true;
            }
            catch (Exception ex)
            {
                IsConfigStatusSuccess = false;
                _auditLogService.AddLog("ERROR", "DPAPI Decrypt Failed", ex.Message);
            }

            Remember();
        }

        private void ReadDataFolder()
        {
            _separateFolders = DataFolderChoice.SeparateFolders(_paths);
            DataFolder = _separateFolders is null ? _paths.DataDir : string.Empty;
            OnPropertyChanged(nameof(DataFolderMore));
        }

        /// <summary>What the fields hold now is what is saved.</summary>
        private void Remember()
        {
            _saved = CurrentValues();
            _savedDataFolder = DataFolder.Trim();
            CountChanges();
        }

        private bool CanSave() => Problem.Length == 0;

        [RelayCommand(CanExecute = nameof(CanSave))]
        public void SaveConfig()
        {
            var folderChosen = false;
            try
            {
                // Checked first so nothing is saved when the data folder is not allowed (its runs folder is part of the sandbox).
                var folder = DataFolder.Trim();
                var folderChanged = folder != _savedDataFolder;
                if (folderChanged && DataFolderChoice.ValidateNew(folder, _paths) is { } invalidFolder)
                {
                    throw new ArgumentException("Data folder: " + invalidFolder);
                }

                var cfg = new AppConfig
                {
                    Language = SelectedLanguage,
                    ThemeMode = SelectedThemeMode,
                    NotificationDurationSeconds = _configService.CurrentConfig.NotificationDurationSeconds,
                    IpcPipeName = string.IsNullOrWhiteSpace(IpcPipeName) ? HostInstance.PipeName : IpcPipeName.Trim(),
                    GatewayMaxPermission = GatewayPolicySettings.ParsePermission(SelectedMaxPermission).ToString(),
                    GatewayEnforceSandbox = EnforceSandbox,
                    GatewayAllowedInputProcesses = GatewayPolicySettings.ParseProcessList(AllowedInputProcesses),
                    GatewayFamilyPlaces = GatewayPolicySettings.ParsePlaces(FamilyPlaces),
                    GatewayAllowOnlineFamilies = AllowOnlineFamilies,
                    EarlyAccess = _configService.CurrentConfig.EarlyAccess,
                    GateClosed = _configService.CurrentConfig.GateClosed,
                };

                // Stricter limits count at once, also when the file cannot be written.
                if (GatewayPolicySettings.ParsePermission(SelectedMaxPermission) is var most && most < _policy.MaxPermission)
                {
                    _policy.MaxPermission = most;
                }

                _policy.EnforceSandbox |= EnforceSandbox;

                var pipeBefore = _configService.CurrentConfig.IpcPipeName;
                if (folderChanged)
                {
                    var skipped = DataFolderChoice.Choose(folder, _paths); // first: it copies files, and when that fails nothing is saved
                    folderChosen = true;
                    if (skipped.Count > 0)
                    {
                        _notificationService?.ShowWarning(_localizationService.GetString("Str_NavSettings"),
                            string.Format(CultureInfo.CurrentCulture, _localizationService.GetString("Str_DataFolderSkipped"), string.Join(", ", skipped)));
                    }
                }

                _configService.SaveConfig(cfg);
                GatewayPolicySettings.Apply(cfg, _policy);

                var tg = new TelegramOptions
                {
                    BotToken = TelegramBotToken,
                    ChatId = TelegramChatId,
                    AskTimeoutMinutes = TelegramTimeoutMinutes > 0 ? TelegramTimeoutMinutes : DefaultTelegramMinutes,
                    Enabled = TelegramEnabled
                };
                _telegramConfigStore.Save(tg);

                IsConfigStatusSuccess = true;
                _auditLogService.AddLog("CONFIG", "Save DPAPI", $"Configuration encrypted and saved at: {_configService.ConfigFilePath}");
                LoadConfigFromService(); // every field shows what was stored, cleaned up as it was
                _notificationService?.ShowSuccess(_localizationService.GetString("Str_NavSettings"), _localizationService.GetString("Str_MsgSettingsSaved"));
                if (!string.Equals(pipeBefore, cfg.IpcPipeName, StringComparison.Ordinal))
                {
                    PipeNameChanged?.Invoke(cfg.IpcPipeName);
                }
            }
            catch (Exception ex)
            {
                IsConfigStatusSuccess = false;
                _auditLogService.AddLog("ERROR", "Save Config Failed", ex.Message);
                _notificationService?.ShowError(_localizationService.GetString("Str_MsgSettingsNotSaved"), ex.Message);
                if (folderChosen)
                {
                    // The folder did change: the page shows what is in use.
                    ReadDataFolder();
                    _savedDataFolder = DataFolder.Trim();
                    _saved![Array.IndexOf(Tracked, nameof(DataFolder))] = _savedDataFolder;
                    CountChanges();
                }
            }
        }

        [RelayCommand]
        public void ReloadConfig()
        {
            LoadConfigFromService();
            _auditLogService.AddLog("CONFIG", "Reload DPAPI", "Configuration reloaded from disk.");
        }

        [RelayCommand]
        public void OpenConfigFolder()
        {
            try
            {
                _configService.OpenConfigFileFolder();
                _auditLogService.AddLog("CONFIG", "Open Folder", $"Opened the configuration folder: {_configService.ConfigFilePath}");
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("ERROR", "Open Config Folder", ex.Message);
            }
        }

        [RelayCommand]
        public async Task TestTelegramAsync()
        {
            if (string.IsNullOrWhiteSpace(TelegramBotToken) || TelegramChatId == 0)
            {
                TelegramTestStatus = _localizationService.GetString("Str_MsgTgUnconfigured");
                IsTelegramTestSuccess = false;
                return;
            }

            try
            {
                TelegramTestStatus = _localizationService.GetString("Str_MsgTgSending");
                var testText = string.Format(_localizationService.GetString("Str_MsgTgTestFmt"), DateTime.Now.ToString("HH:mm:ss"));
                await _telegramClient.SendMessageAsync(TelegramBotToken, TelegramChatId, testText, replyMarkup: null, parseMode: "HTML");
                TelegramTestStatus = _localizationService.GetString("Str_MsgTgTestSuccess");
                IsTelegramTestSuccess = true;
                _auditLogService.AddLog("TELEGRAM", "Test Message", "Sent a test message.");
                _notificationService?.ShowSuccess("Telegram", TelegramTestStatus);
            }
            catch (Exception ex)
            {
                var safeError = TelegramClient.Redact(ex.Message, TelegramBotToken);
                TelegramTestStatus = string.Format(_localizationService.GetString("Str_MsgTgTestFailed"), safeError);
                IsTelegramTestSuccess = false;
                _auditLogService.AddLog("ERROR", "Telegram Test Failed", safeError);
                _notificationService?.ShowError("Telegram", TelegramTestStatus);
            }
        }

        /// <summary>What the button Open shows: the folder in the box, with two separate folders the run folder.</summary>
        public string FolderToOpen => !string.IsNullOrWhiteSpace(DataFolder) ? DataFolder.Trim() : _separateFolders?.Runs ?? _paths.DataDir;

        [RelayCommand]
        public void OpenDataFolder() => OpenFolder(FolderToOpen);

        private void OpenFolder(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{folder}\"", UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("ERROR", "Open Folder", ex.Message);
                _notificationService?.ShowError(_localizationService.GetString("Str_MsgFolderNotOpened"), ex.Message);
            }
        }

        [RelayCommand]
        public void BrowseDataFolder()
        {
            try
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = _localizationService.GetString("Str_DataFolder"),
                    InitialDirectory = Directory.Exists(DataFolder) ? DataFolder : _paths.Root,
                };
                if (dialog.ShowDialog() == true)
                {
                    DataFolder = dialog.FolderName;
                }
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("ERROR", "Browse Data Folder", ex.Message);
            }
        }
    }
}

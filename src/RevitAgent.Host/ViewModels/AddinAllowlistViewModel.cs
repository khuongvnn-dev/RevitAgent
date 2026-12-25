namespace RevitAgent.Host.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.IO;
    using System.Linq;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using RevitAgent.Core.Revit;
    using RevitAgent.Host.Services;

    /// <summary>One line of the allowlist grid. Toggling <see cref="IsEnabled"/> saves at once.</summary>
    public sealed partial class AddinAllowlistRow : ObservableObject
    {
        public AddinAllowlistRow(AddinAllowlistEntry entry)
        {
            Entry = entry;
            _isEnabled = entry.Enabled;
        }

        public AddinAllowlistEntry Entry { get; }

        public string Id => Entry.Id;

        public string Name => Entry.Name;

        public string PathPattern => Entry.PathPattern;

        public string Note => Entry.Note;

        public string AddedAtDisplay => Entry.AddedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");

        [ObservableProperty]
        private bool _isEnabled;

        /// <summary>The name of the row for a screen reader.</summary>
        public override string ToString() => Name;
    }

    /// <summary>
    /// Settings, "Allowed add-ins": the owner's allowlist of unsigned add-ins. This is the ONLY writer of
    /// <c>addin-allowlist.json</c> (no MCP tool can change it).
    /// </summary>
    public partial class AddinAllowlistViewModel : ObservableObject
    {
        private readonly AddinAllowlistStore _store;
        private readonly ILocalizationService _localization;
        private readonly INotificationService? _notifications;
        private bool _loading;

        public AddinAllowlistViewModel(AddinAllowlistStore store, ILocalizationService localization, INotificationService? notifications = null)
        {
            _notifications = notifications;
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _localization = localization ?? throw new ArgumentNullException(nameof(localization));
            Reload();
        }

        public ObservableCollection<AddinAllowlistRow> Items { get; } = new();

        /// <summary>Browse dialog: returns the chosen DLL path or null. Replaceable in tests.</summary>
        public Func<string?> BrowseFile { get; set; } = DefaultBrowse;

        public string FilePath => _store.FilePath;

        [ObservableProperty]
        private string _editName = string.Empty;

        [ObservableProperty]
        private string _editPath = string.Empty;

        [ObservableProperty]
        private string _editNote = string.Empty;

        [ObservableProperty]
        private string? _editingId;

        [ObservableProperty]
        private string _message = string.Empty;

        [ObservableProperty]
        private bool _messageIsError;

        [ObservableProperty]
        private string? _fileError;

        public bool IsEditing => EditingId is not null;

        partial void OnEditingIdChanged(string? value) => OnPropertyChanged(nameof(IsEditing));

        // What was wrong is being corrected.
        partial void OnEditNameChanged(string value) => ClearMessage();

        partial void OnEditPathChanged(string value) => ClearMessage();

        /// <summary>The add-in was saved: the form can close.</summary>
        public event Action? Saved;

        /// <summary>Re-reads the file (also picks up hand edits).</summary>
        [RelayCommand]
        public void Reload()
        {
            var snap = _store.Load();
            _loading = true;
            try
            {
                Items.Clear();
                foreach (var e in snap.Entries)
                {
                    var row = new AddinAllowlistRow(e);
                    row.PropertyChanged += OnRowChanged;
                    Items.Add(row);
                }
            }
            finally
            {
                _loading = false;
            }

            FileError = snap.Error;
        }

        [RelayCommand]
        public void Browse()
        {
            var path = BrowseFile();
            if (!string.IsNullOrWhiteSpace(path))
            {
                EditPath = path;
                if (EditName.Trim().Length == 0)
                {
                    EditName = Path.GetFileNameWithoutExtension(path);
                }
            }
        }

        [RelayCommand]
        public void Save()
        {
            var name = EditName.Trim();
            var pattern = EditPath.Trim();
            if (name.Length == 0)
            {
                SetMessage("Str_AddinErrName", error: true);
                return;
            }

            if (AddinAllowlistPolicy.ValidatePattern(pattern) is { } problem)
            {
                SetMessage(_localization.GetString("Str_AddinErrPattern") + " " + problem, error: true, literal: true);
                return;
            }

            if (IsListed(name, pattern, EditingId))
            {
                SetMessage("Str_AddinErrDuplicate", error: true);
                return;
            }

            try
            {
                if (EditingId is { } id)
                {
                    var row = Items.FirstOrDefault(r => r.Id == id);
                    var updated = (row?.Entry ?? new AddinAllowlistEntry { Id = id }) with
                    {
                        Name = name,
                        PathPattern = pattern,
                        Note = EditNote.Trim(),
                        Enabled = row?.IsEnabled ?? true,
                    };
                    if (!_store.Update(updated))
                    {
                        SetMessage("Str_AddinErrGone", error: true);
                        Reload();
                        return;
                    }
                }
                else
                {
                    _store.Add(new AddinAllowlistEntry { Name = name, PathPattern = pattern, Note = EditNote.Trim(), Enabled = true, AddedAt = DateTimeOffset.Now });
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                SetMessage(ex.Message, error: true, literal: true);
                return;
            }

            Reload();
            ClearForm();
            Saved?.Invoke();
        }

        // The file, not the rows: it may have been edited by hand since they were read.
        private bool IsListed(string name, string pattern, string? except) => _store.Load().Entries.Any(e => e.Id != except &&
            string.Equals(e.Name.Trim(), name, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.PathPattern.Trim().Replace('/', '\\'), pattern.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase));

        [RelayCommand]
        public void Edit(AddinAllowlistRow? row)
        {
            if (row is null)
            {
                return;
            }

            ClearForm();
            EditingId = row.Id;
            EditName = row.Name;
            EditNote = row.Note;
            EditPath = row.PathPattern;
        }

        [RelayCommand]
        public void ClearForm()
        {
            EditingId = null;
            EditName = string.Empty;
            EditNote = string.Empty;
            EditPath = string.Empty;
            ClearMessage();
        }

        private void ClearMessage()
        {
            Message = string.Empty;
            MessageIsError = false;
        }

        [RelayCommand]
        public void Remove(AddinAllowlistRow? row)
        {
            if (row is null)
            {
                return;
            }

            try
            {
                _store.Remove(row.Id);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                SetMessage(ex.Message, error: true, literal: true);
                return;
            }

            if (EditingId == row.Id)
            {
                ClearForm();
            }

            Reload();
            _notifications?.ShowInfo(
                _localization.GetString("Str_AddinTitle"),
                string.Format(System.Globalization.CultureInfo.CurrentCulture, _localization.GetString("Str_AddinRemovedFmt"), row.Name),
                UndoSeconds,
                new RelayCommand(() => PutBack(row.Entry)),
                _localization.GetString("Str_BtnUndo"));
        }

        private const int UndoSeconds = 10;

        private void PutBack(AddinAllowlistEntry entry)
        {
            try
            {
                if (!IsListed(entry.Name.Trim(), entry.PathPattern.Trim(), null)) // added again before Undo
                {
                    _store.Add(entry);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                SetMessage(ex.Message, error: true, literal: true);
            }

            Reload();
        }

        private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_loading || sender is not AddinAllowlistRow row || e.PropertyName != nameof(AddinAllowlistRow.IsEnabled))
            {
                return;
            }

            try
            {
                _store.SetEnabled(row.Id, row.IsEnabled);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                SetMessage(ex.Message, error: true, literal: true);
                Reload();
            }
        }

        private void SetMessage(string keyOrText, bool error, bool literal = false)
        {
            Message = literal ? keyOrText : _localization.GetString(keyOrText);
            MessageIsError = error;
        }

        private static string? DefaultBrowse()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Add-in (*.dll)|*.dll|All files (*.*)|*.*",
                CheckFileExists = true,
            };
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        }
    }
}

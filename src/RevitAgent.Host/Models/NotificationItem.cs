namespace RevitAgent.Host.Models
{
    using System;
    using System.Threading;
    using System.Windows.Input;
    using CommunityToolkit.Mvvm.ComponentModel;

    /// <summary>
    /// Represents an in-app notification item with support for auto-dismiss timers,
    /// cancellation, and interactive action execution.
    /// </summary>
    public sealed class NotificationItem : ObservableObject, IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private bool _isRead;
        private bool _disposed;

        public Guid Id { get; } = Guid.NewGuid();

        public NotificationType Type { get; init; } = NotificationType.Info;

        public string Title { get; init; } = string.Empty;

        public string Message { get; init; } = string.Empty;

        /// <summary>The name of the row for a screen reader.</summary>
        public override string ToString() => Title;

        public DateTime Timestamp { get; } = DateTime.Now;

        public string FormattedTime => Timestamp.ToString("HH:mm:ss");

        public string FormattedFullTime => Timestamp.ToString("HH:mm:ss dd/MM");

        public int DurationSeconds { get; init; } = 3;

        public ICommand? ActionCommand { get; init; }

        public string? ActionLabel { get; init; }

        public bool HasAction => ActionCommand != null && !string.IsNullOrWhiteSpace(ActionLabel);

        public bool IsRead
        {
            get => _isRead;
            set => SetProperty(ref _isRead, value);
        }

        public CancellationToken CancellationToken => _cts.Token;

        public void CancelAutoDismiss()
        {
            try
            {
                if (!_cts.IsCancellationRequested)
                {
                    _cts.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
                // Ignored
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelAutoDismiss();
            _cts.Dispose();
        }
    }
}

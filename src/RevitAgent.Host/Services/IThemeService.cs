namespace RevitAgent.Host.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Service for managing runtime dynamic application themes (Dark, Light, System OS).
    /// </summary>
    public interface IThemeService
    {
        /// <summary>
        /// Current configured theme mode ("System", "Dark", "Light").
        /// </summary>
        string ThemeMode { get; }

        /// <summary>
        /// Active visual theme resolved on screen ("Dark" or "Light").
        /// </summary>
        string ActiveTheme { get; }

        /// <summary>
        /// List of supported theme modes.
        /// </summary>
        IReadOnlyList<string> SupportedThemeModes { get; }

        /// <summary>
        /// Event fired when the active theme changes ("Dark" or "Light").
        /// </summary>
        event Action<string>? ThemeChanged;

        /// <summary>
        /// Sets the theme mode ("System", "Dark", or "Light").
        /// If "System", detects Windows OS theme and dynamically reacts to changes.
        /// </summary>
        void SetThemeMode(string? mode);
    }
}

namespace RevitAgent.Contracts.Bridge
{
    using System;

    /// <summary>
    /// Window classes that the Bridge and the gateway both have to recognise. Compiled into the Bridge as linked source; plain C# for net48
    /// and net8+.
    /// </summary>
    public static class WindowClasses
    {
        /// <summary>A progress bar of Windows, also inside the class name WinForms gives it ("WindowsForms10.msctls_progress32.app.0...").</summary>
        public static bool IsProgressBar(string className) => className.IndexOf("msctls_progress32", StringComparison.OrdinalIgnoreCase) >= 0;
    }
}

using System;
using System.Collections.ObjectModel;
using ManagedShell;
using ManagedShell.WindowsTray;

namespace OpenTaskbar.Services
{
    /// <summary>
    /// Hosts the Windows notification area (system tray) so its icons can live in our menu bar
    /// while the native taskbar is hidden. Built on ManagedShell (MIT), which receives tray
    /// icons alongside Explorer and forwards clicks back to their apps.
    /// </summary>
    public static class SystemTray
    {
        private static ShellManager _shell;
        public static bool Running => _shell != null && !(_shell.NotificationArea?.IsFailed ?? true);
        public static ObservableCollection<NotifyIcon> Icons => _shell?.NotificationArea?.TrayIcons;

        public static void Start()
        {
            if (_shell != null) return;
            try
            {
                var cfg = ShellManager.DefaultShellConfig;
                cfg.EnableTasksService = false;
                cfg.AutoStartTasksService = false;
                cfg.EnableTrayService = true;
                cfg.AutoStartTrayService = true;
                _shell = new ShellManager(cfg);
            }
            catch (Exception ex)
            {
                App.Log(ex);
                _shell = null;
            }
        }

        public static void Stop()
        {
            try { _shell?.Dispose(); } catch { }
            _shell = null;
        }
    }
}

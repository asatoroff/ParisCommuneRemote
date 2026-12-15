using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace ParisCommune.Client;

public partial class App : Application
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ParisCommuneRemote", "startup.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        try
        {
            WriteLog("=== Запуск клиента ===");
            WriteLog($"OS: {Environment.OSVersion}; 64-bit process: {Environment.Is64BitProcess}; .NET: {Environment.Version}");
            base.OnStartup(e);
        }
        catch (Exception ex)
        {
            WriteException("Ошибка OnStartup", ex);
            MessageBox.Show(
                $"Клиент не смог запуститься. Подробности записаны в файл:\n{LogPath}\n\n{ex.Message}",
                "Парижская коммуна — ошибка запуска",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteException("Необработанная ошибка интерфейса", e.Exception);
        MessageBox.Show(
            $"Во время запуска или работы клиента произошла ошибка. Подробности:\n{LogPath}\n\n{e.Exception.Message}",
            "Парижская коммуна — ошибка",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            WriteException("Критическая ошибка приложения", ex);
        else
            WriteLog("Критическая ошибка приложения: " + e.ExceptionObject);
    }

    private static void WriteException(string title, Exception ex)
    {
        WriteLog(title + Environment.NewLine + ex);
    }

    private static void WriteLog(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}",
                Encoding.UTF8);
        }
        catch
        {
            // Диагностика не должна мешать запуску приложения.
        }
    }
}

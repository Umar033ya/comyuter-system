namespace MatrixKiosk;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var singleInstanceMutex = new Mutex(true, @"Local\MatrixKiosk_SingleInstance_Lock", out var createdNew);
        if (!createdNew)
        {
            return;
        }

        // Make sure the global keyboard hook is always removed, even when the process
        // exits unexpectedly or the UI thread throws an unhandled exception.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => KeyboardBlocker.EmergencyUninstall();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => KeyboardBlocker.EmergencyUninstall();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            KeyboardBlocker.EmergencyUninstall();
            try
            {
                MessageBox.Show(
                    $"Kutilmagan xatolik yuz berdi:\n{e.Exception.Message}\n\nDastur yopiladi.",
                    "Matrix Kiosk Xatosi",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch
            {
                // Ignore UI failures while reporting an error
            }

            Application.Exit();
        };

        ApplicationConfiguration.Initialize();
        Application.Run(new KioskForm());

        // Normal exit path: dispose already unhooked, this is a final safety net.
        KeyboardBlocker.EmergencyUninstall();
    }
}

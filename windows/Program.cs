namespace OneEar;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var singleInstance = new Mutex(initiallyOwned: true, "OneEar.SingleInstance", out bool isFirstInstance);
        ApplicationConfiguration.Initialize();

        if (!isFirstInstance)
        {
            MessageBox.Show("OneEar is already running. Look for its icon near the clock.", "OneEar");
            return;
        }

        Application.Run(new MainForm(startInBackground: args.Contains(StartupRegistration.BackgroundArgument)));
    }
}

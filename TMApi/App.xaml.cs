using System.Threading;
using System.Windows;

namespace TMApi;

public partial class App : Application
{
    private Mutex? instanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        instanceMutex = new Mutex(true, @"Local\TMApi.Redux", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show("Приложение уже открыто.", "TMApi");
            Shutdown();
            return;
        }

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instanceMutex?.Dispose();
        base.OnExit(e);
    }
}

using System.Windows;

namespace ConfigPad;

public partial class App : Application
{
    Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, "ConfigPad.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("ConfigPad is already open.", "ConfigPad");
            Shutdown();
            return;
        }
        new MainWindow(e.Args).Show();
    }
}

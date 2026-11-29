using AgyProxyManager.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace AgyProxyManager;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            return SelfTestRunner.Run();
        }

        using var singleInstance = new Mutex(true, @"Local\AgyProxyManager_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            TrayIconService.SignalExistingInstance();
            return 0;
        }

        ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });

        return 0;
    }
}

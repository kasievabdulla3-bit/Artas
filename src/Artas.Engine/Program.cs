using Artas.Infrastructure.Configuration;
using Artas.Infrastructure.Instance;
using System.Text;

namespace Artas.Engine;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected || args.Length != 2 ||
            args[0] != "--desktop" || !int.TryParse(args[1], out var desktopPid) || desktopPid <= 0)
            return 4;
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        var dataDirectory = ArtasConfigStore.UserDataDirectory();
        var acquisition = ArtasInstanceGuard.TryAcquirePrimary(dataDirectory);
        if (acquisition.Status == ArtasInstanceAcquireStatus.Unavailable)
        {
            Console.Error.WriteLine("Artas не смог безопасно проверить единственный экземпляр (" + acquisition.ErrorMessage + "). Запуск остановлен, чтобы не повредить локальное состояние.");
            return 3;
        }

        if (acquisition.Status == ArtasInstanceAcquireStatus.AlreadyRunning)
        {
            var activated = InstanceActivationClient.TryActivateAsync(
                ArtasInstanceNaming.ActivationPipeName(dataDirectory),
                CancellationToken.None).GetAwaiter().GetResult();
            if (activated)
            {
                Console.WriteLine("""{"type":"activated"}""");
                return 0;
            }

            Console.Error.WriteLine("Artas уже запущен, но существующее окно пока не ответило. Используйте горячую клавишу или подождите завершения запуска.");
            return 2;
        }

        using (acquisition.Guard)
        {
            using var channel = new DesktopChannel();
            using var root = new CompositionRoot(channel, desktopPid);
            root.Initialize();
            SynchronizationContext.SetSynchronizationContext(channel);
            using var session = root.Connect();
            channel.Write(new { type = "hello", dataDirectory });
            channel.Run(session);
            SynchronizationContext.SetSynchronizationContext(null);
            return 0;
        }
    }
}

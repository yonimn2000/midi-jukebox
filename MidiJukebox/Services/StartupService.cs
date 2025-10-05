namespace MidiJukebox.Services
{
    public class StartupService(MidiScanner scanner) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Run(scanner.Scan, stoppingToken);
    }
}
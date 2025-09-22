using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using Melanchall.DryWetMidi.Multimedia;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MidiJukebox.Classes;
using MidiJukebox.Options;

namespace MidiJukebox.Services
{
    public class MidiPlayer(IOptions<MidiJukeboxOptions> options, 
        IDbContextFactory<AppDbContext> dbContextFactory, 
        ILogger<MidiPlayer> logger) : IDisposable
    {
        private Playback? Playback { get; set; }
        private OutputDevice? FallbackDevice { get; set; }
        private Dictionary<int, OutputDevice>? OutputDevices { get; set; }

        //public event Action<double>? ProgressChanged;
        public event Action? PlaybackFinished;

        public void Play(int midiID)
        {
            using AppDbContext db = dbContextFactory.CreateDbContext();

            string fileName = db.Midis
                .Where(m => m.MidiFileID == midiID)
                .Select(m => m.FileName)
                .FirstOrDefault() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(fileName))
                return;

            string midiPath = Path.Combine(options.Value.MidiFolder, fileName);

            // Append the extension of either .mid or .midi if it exists.
            midiPath = File.Exists(fileName + ".mid") ? fileName + ".mid" :
                       File.Exists(fileName + ".midi") ? fileName + ".midi" :
                       string.Empty;

            if (string.IsNullOrWhiteSpace(midiPath))
                return;

            MidiFile midiFile = MidiFile.Read(midiPath);
            FallbackDevice = OutputDevice.GetByName(options.Value.MidiFallbackDevice);

            OutputDevices = options.Value.MidiChannelRedirects
                .ToDictionary(kvp => kvp.Key, kvp =>
                {
                    OutputDevice outputDevice = OutputDevice.GetByName(kvp.Value);

                    if (outputDevice == null)
                    {
                        outputDevice = FallbackDevice;
                        logger.LogWarning("Could not find output device {Device}, defaulting to {DefaultDevice}", kvp.Value, options.Value.MidiFallbackDevice);
                    }

                    return outputDevice;
                });

            try
            {
                SilenceAllDevices();

                // Create playback without assigning a device (we will route manually)
                Playback = midiFile.GetPlayback();
                long playbackDuration = Playback.GetDuration<MetricTimeSpan>().TotalMicroseconds;

                // Handle each event
                Playback.EventPlayed += (sender, e) =>
                {
                    if (e.Event is ChannelEvent ce)
                    {
                        if (OutputDevices.TryGetValue(ce.Channel + 1, out var device)) // MIDI channels are 1-16, DryWetMidi uses 0-15.
                            device.SendEvent(ce);
                        else
                            FallbackDevice.SendEvent(ce);
                    }
                    else
                    {
                        // Non-channel events (like meta events), send to fallback.
                        FallbackDevice.SendEvent(e.Event);
                    }

                    //ProgressChanged?.Invoke((double)Playback.GetCurrentTime<MetricTimeSpan>().TotalMicroseconds / playbackDuration);
                };

                Playback.Finished += (sender, e) =>
                {
                    PlaybackFinished?.Invoke();
                };

                Playback.Start();
            }
            catch (Exception)
            {
                logger.LogError("Error during playback of MIDI file {FileName}", midiPath);
                throw;
            }
        }

        public void SilenceAllDevices()
        {
            FallbackDevice?.TurnAllNotesOff();

            foreach (OutputDevice device in OutputDevices?.Values.Distinct() ?? [])
                device.TurnAllNotesOff();
        }

        public void Stop()
        {
            if (Playback != null && Playback.IsRunning)
            {
                Playback.Stop();
                Playback.Dispose();
            }
        }

        public void Dispose()
        {
            Stop();
            FallbackDevice?.Dispose();

            foreach (OutputDevice? device in OutputDevices?.Values.Distinct() ?? [])
                device.Dispose();

            //GC.SuppressFinalize(this);
        }
    }
}
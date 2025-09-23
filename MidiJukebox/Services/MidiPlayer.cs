using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using Melanchall.DryWetMidi.Multimedia;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MidiJukebox.Classes;
using MidiJukebox.Entities;
using MidiJukebox.Options;

namespace MidiJukebox.Services
{
    public class MidiPlayer(IOptions<MidiJukeboxOptions> options, 
        IDbContextFactory<AppDbContext> dbContextFactory, 
        ILogger<MidiPlayer> logger) : IDisposable
    {

        private Playback? Playback { get; set; }
        private OutputDevice? FallbackDevice { get; set; }
        private Dictionary<int, List<OutputDevice>>? ChannelOutputDevices { get; set; }

        public bool IsPlaying => Playback?.IsRunning ?? false;
        public bool Loop
        {
            get => Playback?.Loop ?? false;
            set
            {
                if (Playback != null)
                    Playback.Loop = value;
            }
        }
        public string? CurrentFileName { get; private set; }
        public TimeSpan? CurrentPosition { get; set; }
        public TimeSpan? CurrentDuration { get; set; }

        public event Action? ProgressChanged;
        public event Action? PlaybackFinished;
        public event Action? StateChanged;

        public void Play(int midiID)
        {
            Stop();

            using AppDbContext db = dbContextFactory.CreateDbContext();

            Midi? midi = db.Midis.FirstOrDefault(m => m.MidiFileID == midiID);

            if (midi == null)
                return;

            string midiPath = Path.Combine(options.Value.MidiFolder, midi.FileName);

            CurrentFileName = midi.DisplayName;

            // Append the extension of either .mid or .midi if it exists.
            midiPath = File.Exists(midiPath + ".mid") ? midiPath + ".mid" :
                       File.Exists(midiPath + ".midi") ? midiPath + ".midi" :
                       string.Empty;

            if (string.IsNullOrWhiteSpace(midiPath))
                return;

            MidiFile midiFile = MidiFile.Read(midiPath);

            FallbackDevice = OutputDevice.GetByName(options.Value.MidiFallbackDevice);
            ChannelOutputDevices = [];

            foreach (KeyValuePair<string, List<int>> deviceChannels in options.Value.MidiDeviceChannelRedirects)
            {
                foreach (int channel in deviceChannels.Value)
                {
                    OutputDevice? outputDevice = OutputDevice.GetAll().FirstOrDefault(d => d.Name == deviceChannels.Key);

                    if (outputDevice == null)
                        logger.LogWarning("Could not find output device {Device}, defaulting to {DefaultDevice}", deviceChannels.Key, options.Value.MidiFallbackDevice);
                    else
                    {
                        if (!ChannelOutputDevices.ContainsKey(channel))
                            ChannelOutputDevices[channel] = [];

                        ChannelOutputDevices[channel].Add(outputDevice);
                    }
                }
            }

            try
            {
                //SilenceAllDevices();

                // Create playback without assigning a device (we will route manually)
                Playback = midiFile.GetPlayback();
                CurrentPosition = new TimeSpan();
                CurrentDuration = TimeSpan.FromMilliseconds(Playback.GetDuration<MetricTimeSpan>().TotalMilliseconds);

                // Handle each event
                Playback.EventPlayed += (sender, e) =>
                {
                    if (!Playback.IsRunning)
                        return;

                    try
                    {
                        if (e.Event is ChannelEvent ce)
                        {
                            if (ChannelOutputDevices.TryGetValue(ce.Channel + 1, out List<OutputDevice>? devices)) // MIDI channels are 1-16, DryWetMidi uses 0-15.
                                foreach (OutputDevice device in devices)
                                    device.SendEvent(ce);
                            else
                                FallbackDevice.SendEvent(ce);
                        }
                        else
                        {
                            // Non-channel events (like meta events), send to fallback.
                            FallbackDevice.SendEvent(e.Event);
                        }

                        CurrentPosition = TimeSpan.FromMilliseconds(Playback.GetCurrentTime<MetricTimeSpan>().TotalMilliseconds);
                        ProgressChanged?.Invoke();
                    }
                    catch (Exception)
                    {
                        Stop();
                    }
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

            StateChanged?.Invoke();
        }

        public void SilenceAllDevices()
        {
            FallbackDevice?.TurnAllNotesOff();

            foreach (OutputDevice device in ChannelOutputDevices?.Values.SelectMany(x => x).Distinct() ?? [])
                device.TurnAllNotesOff();
        }

        public void Stop()
        {
            if (Playback != null && Playback.IsRunning)
            {
                CurrentFileName = null;
                Playback.Stop();
                //SilenceAllDevices();
                StateChanged?.Invoke();
            }
        }

        /*public void Pause()
        {
            if (Playback != null && Playback.IsRunning)
                Playback.Stop();
        }*/

        public void Seek(TimeSpan position)
        {
            if (Playback != null)
            {
                SilenceAllDevices();
                Playback.MoveToTime(new MetricTimeSpan(position));
                CurrentPosition = position;
                ProgressChanged?.Invoke();
            }
        }

        public void Dispose()
        {
            Stop();

            FallbackDevice?.Dispose();

            foreach (OutputDevice? device in ChannelOutputDevices?.Values.SelectMany(x => x).Distinct() ?? [])
                device.Dispose();

            Playback?.Dispose();
            //GC.SuppressFinalize(this);
        }
    }
}
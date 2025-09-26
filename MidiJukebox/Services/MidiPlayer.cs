using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using Melanchall.DryWetMidi.Multimedia;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MidiJukebox.Classes;
using MidiJukebox.Entities;
using MidiJukebox.Options;
using System.Collections.ObjectModel;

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
        public bool Loop { get; set; } = true;
        public Track? CurrentMidi { get; private set; }
        public TimeSpan? CurrentPosition { get; private set; }
        public TimeSpan? CurrentDuration { get; private set; }
        public ObservableCollection<int> MidiQueue { get; private set; } = [];

        public event Action? StateChanged;

        public void Play(int trackID)
        {
            Stop();

            using AppDbContext db = dbContextFactory.CreateDbContext();

            Track? midi = db.Tracks.FirstOrDefault(m => m.TrackID == trackID);

            if (midi == null)
                return;

            string midiPath = Path.Combine(options.Value.MidiFolder, midi.FileName);

            // Append the extension of either .mid or .midi if it exists.
            midiPath = File.Exists(midiPath + ".mid") ? midiPath + ".mid" :
                       File.Exists(midiPath + ".midi") ? midiPath + ".midi" :
                       string.Empty;

            if (string.IsNullOrWhiteSpace(midiPath))
                return;

            MidiFile midiFile = MidiFile.Read(midiPath);

            CurrentMidi = midi;

            InitializeOutputDevices();

            try
            {
                Playback = midiFile.GetPlayback();
                CurrentPosition = TimeSpan.Zero;
                CurrentDuration = TimeSpan.FromMilliseconds(Playback.GetDuration<MetricTimeSpan>().TotalMilliseconds);
                
                Playback.EventPlayed += GetEventPlayedHandler;
                Playback.Finished += GetPlaybackFinishedHandler;

                Playback.Start();
            }
            catch (Exception)
            {
                logger.LogError("Error during playback of MIDI file {FileName}", midiPath);
                throw;
            }

            StateChanged?.Invoke();
        }

        private void InitializeOutputDevices()
        {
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
        }

        private void GetPlaybackFinishedHandler(object? sender, EventArgs e)
        {
            if (HasNext())
                Next();
            else if (Loop && MidiQueue.Count != 0)
                PlayQueue();
            else
                Stop();
        }

        private void GetEventPlayedHandler(object? sender, MidiEventPlayedEventArgs e)
        {
            if (Playback == null || !Playback.IsRunning)
                return;

            try
            {
                if (e.Event is ChannelEvent ce)
                {
                    // MIDI channels are 1-16, DryWetMidi uses 0-15.
                    if (ChannelOutputDevices?.TryGetValue(ce.Channel + 1, out List<OutputDevice>? devices) ?? false)
                        foreach (OutputDevice device in devices)
                            device.SendEvent(ce);
                    else
                        FallbackDevice?.SendEvent(ce);
                }
                else
                {
                    FallbackDevice?.SendEvent(e.Event); // Non-channel events (like meta events), send to fallback.
                }

                CurrentPosition = TimeSpan.FromMilliseconds(Playback.GetCurrentTime<MetricTimeSpan>().TotalMilliseconds);
                StateChanged?.Invoke();
            }
            catch (Exception)
            {
                Stop();
            }
        }

        public void SilenceAllDevices()
        {
            FallbackDevice?.TurnAllNotesOff();

            foreach (OutputDevice device in ChannelOutputDevices?.Values.SelectMany(x => x).Distinct() ?? [])
                device.TurnAllNotesOff();
        }

        public void Stop()
        {
            CurrentMidi = null;
            CurrentDuration = null;
            CurrentPosition = null;

            Pause();
            FallbackDevice?.Dispose();

            foreach (OutputDevice? device in ChannelOutputDevices?.Values.SelectMany(x => x).Distinct() ?? [])
                device.Dispose();
        }

        public void TogglePlayPause()
        {
            if (Playback == null)
                return;

            if (Playback.IsRunning)
                Pause();
            else
                Resume();
        }

        public void Resume()
        {
            if (Playback == null || Playback.IsRunning)
                return;

            Playback.Start();
            StateChanged?.Invoke();
        }

        public void Pause()
        {
            if (Playback == null || !Playback.IsRunning)
                return;

            Playback.Stop();
            SilenceAllDevices();
            StateChanged?.Invoke();
        }

        public void Seek(TimeSpan position)
        {
            if (Playback == null)
                return;

            SilenceAllDevices();
            Playback.MoveToTime(new MetricTimeSpan(position));
            CurrentPosition = position;
            StateChanged?.Invoke();
        }

        public void MoveToStart() => Seek(TimeSpan.Zero);

        public void Previous()
        {
            if (MidiQueue.Count <= 1 || CurrentPosition > TimeSpan.FromSeconds(3))
                MoveToStart();
            else
                Play(MidiQueue[Math.Max(0, MidiQueue.IndexOf(CurrentMidi!.TrackID) - 1)]);
        }

        public bool HasNext() => MidiQueue.Count > 0 && CurrentMidi != null && MidiQueue.IndexOf(CurrentMidi.TrackID) < MidiQueue.Count - 1;

        public void Next()
        {
            if (!HasNext())
                return;

            Play(MidiQueue[MidiQueue.IndexOf(CurrentMidi!.TrackID) + 1]);
        }

        public void PlayNow(int trackID)
        {
            EnqueueNext(trackID);

            if (CurrentMidi?.TrackID != trackID)
            {
                Play(trackID);
            }
        }

        public void Enqueue(int trackID)
        {
            if (!MidiQueue.Contains(trackID))
                MidiQueue.Add(trackID);

            if (CurrentMidi == null)
                PlayQueue();
        }

        public void EnqueueLast(int trackID)
        {
            DequeueMidi(trackID);
            MidiQueue.Add(trackID);

            if (CurrentMidi == null)
                PlayQueue();
        }

        public void EnqueueNext(int trackID)
        {
            if (CurrentMidi == null || !MidiQueue.Contains(CurrentMidi.TrackID))
            {
                Enqueue(trackID);
                return;
            }

            // Remove from current position.
            DequeueMidi(trackID);
            // Insert after current playing midi.
            MidiQueue.Insert(MidiQueue.IndexOf(CurrentMidi.TrackID) + 1, trackID);

            if (CurrentMidi == null)
                PlayQueue();
        }

        public void DequeueMidi(int trackID)
        {
            MidiQueue.Remove(trackID);
        }

        public void ClearQueue()
        {
            MidiQueue.Clear();
        }

        public void ShuffleQueue()
        {
            Random rng = new();
            int? currentMidiID = CurrentMidi?.TrackID;
            List<int> originalQueue = MidiQueue.ToList();

            MidiQueue.Clear();

            // Add current file to start of queue.
            if (currentMidiID.HasValue)
                MidiQueue.Add(currentMidiID.Value);

            foreach (int q in originalQueue.Where(q => currentMidiID != q).OrderBy(x => rng.Next()))
                MidiQueue.Add(q);
        }

        public void EnqueuePlaylist(int playlistID)
        {
            using AppDbContext db = dbContextFactory.CreateDbContext();

            db.PlaylistTracks
                .Where(pm => pm.PlaylistID == playlistID)
                .OrderBy(pm => pm.Order)
                .ThenBy(pm => pm.TrackID)
                .Select(pm => pm.TrackID)
                .ToList()
                .ForEach(Enqueue);

            if (CurrentMidi == null)
                PlayQueue();
        }

        public void PlayPlaylist(int playlistID)
        {
            ClearQueue();
            EnqueuePlaylist(playlistID);
            PlayQueue();
        }

        public void PlayQueue()
        {
            if (MidiQueue.Count != 0)
                Play(MidiQueue.First());
        }

        public int? GetQueuePosition() => CurrentMidi == null ? null : MidiQueue.IndexOf(CurrentMidi.TrackID) + 1;

        public void Dispose()
        {
            Stop();

            Playback?.Dispose();
            //GC.SuppressFinalize(this);
        }
    }
}
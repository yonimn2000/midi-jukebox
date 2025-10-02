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
    public class MidiPlayer(IOptionsMonitor<MidiJukeboxOptions> options,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<MidiPlayer> logger) : IDisposable
    {
        private Playback? Playback { get; set; }
        private OutputDevice? FallbackDevice { get; set; }
        private Dictionary<int, List<OutputDevice>>? ChannelOutputDevices { get; set; }
        private IDisposable? OptionsChangeToken { get; set; }

        public bool IsPlaying => Playback?.IsRunning ?? false;
        public bool Loop { get; set; } = true;
        public bool LoopSingle { get => Playback?.Loop ?? false; set { if (Playback != null) Playback.Loop = value; } }
        public Track? CurrentTrack { get; private set; }
        public TimeSpan? CurrentPosition { get; private set; }
        public TimeSpan? CurrentDuration { get; private set; }
        public ObservableCollection<Track> TrackQueue { get; private set; } = [];

        public event Action? StateChanged;
        public event Action<string>? PlayerInfoMessage;
        public event Action<string>? PlayerErrorMessage;

        public void Play(int trackID)
        {
            using AppDbContext db = dbContextFactory.CreateDbContext();

            Track? track = db.Tracks.FirstOrDefault(m => m.TrackID == trackID);

            if (track != null)
                Play(track);
        }

        public void Play(Track track)
        {
            Stop();

            OptionsChangeToken = options.OnChange(_ => { if (IsPlaying) Play(track); else Stop(); }); // Re-initialize on options change.

            string trackPath = Path.Combine(options.CurrentValue.TrackFolder, track.FileName);

            // Append the extension of either .mid or .midi if it exists.
            trackPath = File.Exists(trackPath + ".mid") ? trackPath + ".mid" :
                       File.Exists(trackPath + ".midi") ? trackPath + ".midi" :
                       string.Empty;

            if (string.IsNullOrWhiteSpace(trackPath))
            {
                logger.LogError("Track {TrackID} not found: {FileName}", track.TrackID, track.FileName);
                PlayerErrorMessage?.Invoke($"Track '{track}' not found.");
                Dequeue(track);
                return;
            }

            MidiFile midiFile = MidiFile.Read(trackPath).ApplyChannelDelays(options.CurrentValue.MidiDeviceChannelRedirects.Values.SelectMany(d => d).ToDictionary(kv => kv.Key - 1, kv => kv.Value));

            CurrentTrack = track;
            StateChanged?.Invoke();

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
                logger.LogError("Error during playback of Track {FileName}", trackPath);
                PlayerErrorMessage?.Invoke($"Error playing track '{track}'.");
                throw;
            }

            StateChanged?.Invoke();
        }

        private void InitializeOutputDevices()
        {
            FallbackDevice = OutputDevice.GetByName(options.CurrentValue.MidiFallbackDevice);
            ChannelOutputDevices = [];

            foreach (KeyValuePair<string, Dictionary<int, int>> deviceChannels in options.CurrentValue.MidiDeviceChannelRedirects)
            {
                foreach (KeyValuePair<int, int> channelDelay in deviceChannels.Value)
                {
                    OutputDevice? outputDevice = OutputDevice.GetAll().FirstOrDefault(d => d.Name == deviceChannels.Key);

                    if (outputDevice == null)
                    {
                        logger.LogWarning("Could not find output device {Device}, defaulting to {DefaultDevice}", deviceChannels.Key, options.CurrentValue.MidiFallbackDevice);
                        //PlayerErrorMessage?.Invoke($"Could not find output device '{deviceChannels.Key}', defaulting to '{options.Value.MidiFallbackDevice}'.");
                    }
                    else
                    {
                        if (!ChannelOutputDevices.ContainsKey(channelDelay.Key))
                            ChannelOutputDevices[channelDelay.Key] = [];

                        ChannelOutputDevices[channelDelay.Key].Add(outputDevice);
                    }
                }
            }
        }

        private void GetPlaybackFinishedHandler(object? sender, EventArgs e)
        {
            if (HasNext())
                Next();
            else if (Loop && TrackQueue.Count != 0)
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
            }
            catch (Exception ex)
            {
                Stop();
                logger.LogError(ex, "Error during playback of Track {TrackID}", CurrentTrack?.TrackID);
                PlayerErrorMessage?.Invoke($"Error during playback of track '{CurrentTrack}'.");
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
            OptionsChangeToken?.Dispose();
            CurrentTrack = null;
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
            if (TrackQueue.Count <= 1 || CurrentPosition > TimeSpan.FromSeconds(3))
                MoveToStart();
            else if (CurrentTrack != null)
                Play(TrackQueue[Math.Max(0, TrackQueue.IndexOf(CurrentTrack) - 1)]);
        }

        public bool HasNext() => TrackQueue.Count > 0 && CurrentTrack != null && TrackQueue.IndexOf(CurrentTrack) < TrackQueue.Count - 1;

        public void Next()
        {
            if (!HasNext())
                return;

            if (CurrentTrack != null)
                Play(TrackQueue[TrackQueue.IndexOf(CurrentTrack) + 1]);
        }

        public void PlayNow(Track track)
        {
            EnqueueNext(track);

            if (CurrentTrack != track)
                Play(track);
        }

        public void Enqueue(Track track)
        {
            if (!TrackQueue.Contains(track))
                TrackQueue.Add(track);

            if (CurrentTrack == null)
                PlayQueue();
        }

        public void EnqueueLast(Track track)
        {
            Dequeue(track);
            TrackQueue.Add(track);

            if (CurrentTrack == null)
                PlayQueue();
        }

        public void EnqueueNext(Track track)
        {
            if (CurrentTrack == null || !TrackQueue.Contains(CurrentTrack))
            {
                Enqueue(track);
                return;
            }

            Dequeue(track);

            TrackQueue.Insert(TrackQueue.IndexOf(CurrentTrack) + 1, track); // Insert after current track.

            if (CurrentTrack == null)
                PlayQueue();
        }

        public void Dequeue(Track track)
        {
            TrackQueue.Remove(track);
        }

        public void ClearQueue()
        {
            TrackQueue.Clear();
            Stop();
            PlayerInfoMessage?.Invoke("Queue cleared.");
        }

        public void ShuffleQueue()
        {
            Random rng = new();
            List<Track> originalQueue = TrackQueue.ToList();

            TrackQueue.Clear();

            // Add current track to start of queue.
            if (CurrentTrack != null)
                TrackQueue.Add(CurrentTrack);

            foreach (Track track in originalQueue.Where(q => CurrentTrack == null || !CurrentTrack.Equals(q)).OrderBy(x => rng.Next()))
                TrackQueue.Add(track);

            PlayerInfoMessage?.Invoke("Queue shuffled.");
        }

        public void EnqueuePlaylist(int playlistID)
        {
            using AppDbContext db = dbContextFactory.CreateDbContext();

            db.PlaylistTracks
                .Where(pm => pm.PlaylistID == playlistID)
                .OrderBy(pm => pm.Order)
                .ThenBy(pm => pm.TrackID)
                .Select(pm => pm.Track)
                .ToList()
                .ForEach(Enqueue);

            if (CurrentTrack == null)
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
            if (TrackQueue.Count != 0)
                Play(TrackQueue.First());
        }

        public int? GetQueuePosition() => CurrentTrack == null ? null : TrackQueue.IndexOf(CurrentTrack) + 1;
        public TimeSpan GetQueueDuration() => TimeSpan.FromSeconds(TrackQueue.Sum(t => t.Duration));

        public void CycleLoopState()
        {
            // Loop through states: Off -> Single -> All.
            if (!Loop && !LoopSingle)
                LoopSingle = true;
            else if (LoopSingle)
            {
                LoopSingle = false;
                Loop = true;
            }
            else
                Loop = false;

            StateChanged?.Invoke();
        }

        public List<string> GetOutputDeviceNames() => OutputDevice.GetAll().Select(d => d.Name).Order().Distinct().ToList();

        public List<string> GetUnavailableOutputDeviceNames()
        {
            HashSet<string> availableDevices = GetOutputDeviceNames().ToHashSet();

            return options.CurrentValue.MidiDeviceChannelRedirects.Keys.Where(d => !availableDevices.Contains(d)).ToList();
        }

        public void Dispose()
        {
            Stop();

            Playback?.Dispose();
            //GC.SuppressFinalize(this);
        }
    }
}
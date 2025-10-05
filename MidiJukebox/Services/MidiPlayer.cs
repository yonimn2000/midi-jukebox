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
        private Dictionary<int, OutputDevice>? ChannelOutputDevices { get; set; }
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

            if (string.IsNullOrWhiteSpace(trackPath))
            {
                logger.LogError("Track {TrackID} not found: {FileName}", track.TrackID, track.FileName);
                PlayerErrorMessage?.Invoke($"Track '{track}' not found.");
                Dequeue(track);
                return;
            }

            // Verify each channel is only redirected to one device.
            if (options.CurrentValue.MidiChannelRedirects.GroupBy(r => r.Channel).Any(g => g.Count() > 1))
            {
                const string message = "Cannot redirect the same MIDI channel to multiple output devices.";
                logger.LogError(message);
                PlayerErrorMessage?.Invoke(message);
                Dequeue(track);
                return;
            }

            // Verify the redirected device-delay pairs are the same across all channels.
            if (options.CurrentValue.MidiChannelRedirects.GroupBy(r => (r.Device, r.DelayMs ?? 0)).Count() != options.CurrentValue.MidiChannelRedirects.GroupBy(r => r.Device).Count())
            {
                const string message = "Cannot have different delays for the same output device.";
                logger.LogError(message);
                PlayerErrorMessage?.Invoke(message);
                Dequeue(track);
                return;
            }

            HashSet<string> outputDeviceNames = OutputDevice.GetAll().Select(d => d.Name).ToHashSet();
            MidiFile midiFile = MidiFile
                .Read(trackPath)
                .ApplyChannelDelays(options.CurrentValue.MidiChannelRedirects
                    .Where(x => (x.DelayMs ?? 0) != 0)
                    .Where(x => outputDeviceNames.Contains(x.Device))
                    .ToDictionary(x => x.Channel - 1, x => x.DelayMs!.Value));

            CurrentTrack = track;
            StateChanged?.Invoke();

            try
            {
                InitializeOutputDevices();
            }
            catch (Exception e)
            {
                logger.LogError(e, e.Message);
                PlayerErrorMessage?.Invoke(e.Message);
                Dequeue(track);
                return;
            }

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
            Dictionary<string, OutputDevice> outputDevices = OutputDevice.GetAll().ToDictionary(d => d.Name);

            ChannelOutputDevices = [];
            FallbackDevice = outputDevices.GetValueOrDefault(options.CurrentValue.MidiFallbackDevice);

            if (FallbackDevice == null)
            {
                FallbackDevice = outputDevices.First().Value;
                logger.LogWarning("Could not find fallback device {Device}, defaulting to {DefaultDevice}", options.CurrentValue.MidiFallbackDevice, FallbackDevice?.Name);
            }

            if (FallbackDevice == null && outputDevices.Count == 0)
            {
                const string message = "No MIDI output devices available.";
                logger.LogError(message);
                PlayerErrorMessage?.Invoke(message);
                throw new InvalidOperationException(message);
            }

            foreach (var midiChannelRedirect in options.CurrentValue.MidiChannelRedirects)
            {
                if (outputDevices.TryGetValue(midiChannelRedirect.Device, out OutputDevice? outputDevice))
                    ChannelOutputDevices[midiChannelRedirect.Channel] = outputDevice;
                else
                    logger.LogWarning("Could not find output device {Device}, defaulting to {DefaultDevice}", midiChannelRedirect.Device, FallbackDevice?.Name);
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
                    if (ChannelOutputDevices?.TryGetValue(ce.Channel + 1, out OutputDevice? device) ?? false)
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

            foreach (OutputDevice device in ChannelOutputDevices?.Values.Distinct() ?? [])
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

            foreach (OutputDevice? device in ChannelOutputDevices?.Values.Distinct() ?? [])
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

        public void Enqueue(params Track[] tracks)
        {
            foreach (Track track in tracks)
                if (!TrackQueue.Contains(track))
                    TrackQueue.Add(track);

            if (CurrentTrack == null)
                PlayQueue();
        }

        public void EnqueueLast(params Track[] tracks)
        {
            foreach (Track track in tracks)
            {
                Dequeue(track);
                TrackQueue.Add(track);
            }

            if (CurrentTrack == null)
                PlayQueue();
        }

        public void EnqueueNext(params Track[] tracks)
        {
            if (CurrentTrack == null || !TrackQueue.Contains(CurrentTrack))
            {
                Enqueue(tracks);
                return;
            }

            Dequeue(tracks);

            foreach (Track track in tracks.Reverse()) // Reverse to maintain order when inserting.
                TrackQueue.Insert(TrackQueue.IndexOf(CurrentTrack) + 1, track); // Insert after current track.

            if (CurrentTrack == null)
                PlayQueue();
        }

        public void Dequeue(params Track[] tracks)
        {
            foreach (Track track in tracks)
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

            Enqueue(db.PlaylistTracks
                .Where(pm => pm.PlaylistID == playlistID)
                .OrderBy(pm => pm.Order)
                .ThenBy(pm => pm.TrackID)
                .Select(pm => pm.Track)
                .ToArray());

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
        public TimeSpan GetQueueDuration() => TimeSpan.FromSeconds(TrackQueue.Sum(t => t.DurationSeconds));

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

        public List<string> GetOutputDeviceNames() => OutputDevice.GetAll().Select(d => d.Name).Distinct().Order().ToList();

        public List<string> GetUnavailableOutputDeviceNames()
        {
            HashSet<string> availableDevices = GetOutputDeviceNames().ToHashSet();

            return options.CurrentValue.MidiChannelRedirects.Select(r => r.Device).Where(d => !availableDevices.Contains(d)).Distinct().Order().ToList();
        }

        public void Dispose()
        {
            Stop();

            Playback?.Dispose();
            //GC.SuppressFinalize(this);
        }
    }
}
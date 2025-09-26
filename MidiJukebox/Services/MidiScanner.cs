using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MidiJukebox.Classes;
using MidiJukebox.Entities;
using MidiJukebox.Options;
using System.Collections.Concurrent;

namespace MidiJukebox.Services
{
    public class MidiScanner(IOptions<MidiJukeboxOptions> options, IDbContextFactory<AppDbContext> dbContextFactory, ILogger<MidiScanner> logger)
    {
        public bool IsScanning { get; set; }

        public event Action<string>? ScanCompleted;

        public async Task ScanAsync() => await Task.Run(Scan);

        public void Scan()
        {
            if (IsScanning)
            {
                logger.LogInformation("Scan already in progress, skipping.");
                return;
            }

            IsScanning = true;

            using AppDbContext db = dbContextFactory.CreateDbContext();

            HashSet<string> filesInDb = db.Tracks.Select(m => m.FileName).ToHashSet();

            HashSet<string> files = Directory.GetFiles(options.Value.TrackFolder)
                .Where(f => f.EndsWith(".mid", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".midi", StringComparison.OrdinalIgnoreCase))
                .ToHashSet();

            HashSet<string> dbFilesToDelete = filesInDb.Except(files.Select(f => Path.GetFileNameWithoutExtension(f))).ToHashSet();

            ConcurrentBag<Track> newTracks = [];

            string errorFolder = Path.Combine(options.Value.TrackFolder, "Error");

            Directory.CreateDirectory(errorFolder);

            Parallel.ForEach(files, file =>
            {
                string fileName = Path.GetFileNameWithoutExtension(file);

                try
                {
                    if (!filesInDb.Contains(fileName))
                    {
                        MidiFile midiFile = MidiFile.Read(file);

                        newTracks.Add(new Track
                        {
                            FileName = fileName,
                            Duration = (int)Math.Round(GetMidiDuration(midiFile)),
                            PianoPercent = GetChannel1NoteOnPercent(midiFile),
                        });
                    }
                }
                catch (Exception e)
                {
                    logger.LogWarning("Error reading MIDI file {FileName}, skipping: {Error}", file, e.Message);

                    // Move file to Error folder.
                    string destFile = Path.Combine(errorFolder, Path.GetFileName(file));

                    if (!File.Exists(destFile))
                        File.Move(file, destFile);
                }
            });

            db.Tracks.RemoveRange(db.Tracks.Where(m => dbFilesToDelete.Contains(m.FileName)));
            db.Tracks.AddRange(newTracks);
            db.SaveChanges();

            logger.LogInformation("Added {NewCount} new tracks. Removed {DeleteCount} tracks from database.", newTracks.Count, dbFilesToDelete.Count);

            IsScanning = false;
            ScanCompleted?.Invoke($"Added {newTracks.Count} new tracks." 
                + (dbFilesToDelete.Count == 0 ? "" : $" Removed {dbFilesToDelete.Count} tracks from database."));
        }

        private static double GetMidiDuration(MidiFile midiFile)
        {
            return midiFile.GetDuration<MetricTimeSpan>().TotalSeconds;
        }

        private static float GetChannel1NoteOnPercent(MidiFile midiFile)
        {
            long totalNoteOns = 0;
            long channel1NoteOns = 0;

            foreach (var track in midiFile.GetTrackChunks())
            {
                foreach (var midiEvent in track.Events)
                {
                    if (midiEvent is NoteOnEvent noteOn && noteOn.Velocity > 0)
                    {
                        totalNoteOns++;

                        if (noteOn.Channel == 0) // Channel 1 is index 0
                            channel1NoteOns++;
                    }
                }
            }

            return totalNoteOns == 0 ? 0f : (float)channel1NoteOns / totalNoteOns;
        }
    }
}
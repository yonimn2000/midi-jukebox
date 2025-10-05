using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MidiJukebox.Classes;
using MidiJukebox.Entities;
using MidiJukebox.Options;

namespace MidiJukebox.Services
{
    public class MidiScanner(IOptions<MidiJukeboxOptions> options, 
        IDbContextFactory<AppDbContext> dbContextFactory, 
        ILogger<MidiScanner> logger)
    {
        private const int BatchSize = 1000;

        public bool IsScanning { get; set; }

        public event Action<string>? ScanCompleted;

        public Task ScanAsync() => Task.Run(Scan);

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

            HashSet<string> filesRelative = files
                .Select(f => Path.GetRelativePath(options.Value.TrackFolder, f))
                .ToHashSet();

            HashSet<string> dbFilesToDelete = filesInDb.Except(filesRelative).ToHashSet();

            string errorFolder = Path.Combine(options.Value.TrackFolder, "Error");
            Directory.CreateDirectory(errorFolder);

            // Prepare for batching
            List<Track> batch = new List<Track>(BatchSize);
            int totalAdded = 0;

            Parallel.ForEach(files, file =>
            {
                try
                {
                    string relativeFilePath = Path.GetRelativePath(options.Value.TrackFolder, file);

                    if (!filesInDb.Contains(relativeFilePath))
                    {
                        MidiFile midiFile = MidiFile.Read(file);

                        Track track = new Track
                        {
                            FileName = relativeFilePath,
                            Name = Path.GetFileNameWithoutExtension(file),
                            DurationSeconds = (int)Math.Round(GetMidiDuration(midiFile)),
                            PianoPercent = GetChannel1NoteOnPercent(midiFile),
                        };

                        lock (batch)
                        {
                            batch.Add(track);

                            if (batch.Count >= BatchSize)
                            {
                                // Save batch to DB
                                db.Tracks.AddRange(batch);
                                db.SaveChanges();
                                totalAdded += batch.Count;
                                batch.Clear();
                            }
                        }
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

            // Save any remaining tracks in the last batch
            if (batch.Count > 0)
            {
                db.Tracks.AddRange(batch);
                db.SaveChanges();
                totalAdded += batch.Count;
            }

            // Remove deleted files from DB
            db.Tracks.RemoveRange(db.Tracks.Where(m => dbFilesToDelete.Contains(m.FileName)));
            db.SaveChanges();

            logger.LogInformation("Added {NewCount} new tracks. Removed {DeleteCount} tracks from database.", totalAdded, dbFilesToDelete.Count);

            IsScanning = false;
            ScanCompleted?.Invoke($"Added {totalAdded} new tracks."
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
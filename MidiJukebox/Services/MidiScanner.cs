using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using Microsoft.Extensions.Options;
using MidiJukebox.Classes;
using MidiJukebox.Entities;
using MidiJukebox.Options;
using System.Collections.Concurrent;

namespace MidiJukebox.Services
{
    public class MidiScanner(IOptions<MidiJukeboxOptions> options, AppDbContext db, ILogger<MidiScanner> logger)
    {
        public void Scan()
        {
            HashSet<string> filesInDb = db.Midis.Select(m => m.FileName).ToHashSet();

            HashSet<string> files = Directory.GetFiles(options.Value.MidiFolder)
                .Where(f => f.EndsWith(".mid", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".midi", StringComparison.OrdinalIgnoreCase))
                .ToHashSet();

            HashSet<string> dbFilesToDelete = filesInDb.Except(files.Select(f => Path.GetFileNameWithoutExtension(f))).ToHashSet();

            ConcurrentBag<Midi> newMidis = [];

            string errorFolder = Path.Combine(options.Value.MidiFolder, "Error");

            Directory.CreateDirectory(errorFolder);

            Parallel.ForEach(files, file =>
            {
                string fileName = Path.GetFileNameWithoutExtension(file);

                try
                {
                    if (!filesInDb.Contains(fileName))
                    {
                        MidiFile midiFile = MidiFile.Read(file);

                        newMidis.Add(new Midi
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

            logger.LogInformation("Found {NewCount} new MIDI files, removing {DeleteCount} deleted files from database.", newMidis.Count, dbFilesToDelete.Count);

            db.Midis.RemoveRange(db.Midis.Where(m => dbFilesToDelete.Contains(m.FileName)));
            db.Midis.AddRange(newMidis);
            db.SaveChanges();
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
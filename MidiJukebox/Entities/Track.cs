using MidiJukebox.Classes;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace MidiJukebox.Entities
{
    public class Track
    {
        [Key]
        public int TrackID { get; set; }

        public string FileName { get; set; }
        public string? CustomName { get; set; }
        public int Duration { get; set; }
        public float PianoPercent { get; set; }

        [NotMapped]
        public string DisplayName => string.IsNullOrWhiteSpace(CustomName) ? FileName : CustomName;

        [NotMapped]
        public string DurationString => TimeSpan.FromSeconds(Duration).ToDurationString();

        public virtual IList<PlaylistTrack> PlaylistTracks { get; set; } = [];

        public override int GetHashCode() => TrackID.GetHashCode();
        public override bool Equals(object? obj) => obj is Track track && track.TrackID == TrackID;
        public override string ToString() => DisplayName;
    }
}
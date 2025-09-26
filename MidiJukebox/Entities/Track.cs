using MidiJukebox.Classes;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Xml.Linq;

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
        public string DurationString => Duration.ToDurationString();

        public virtual IList<PlaylistTrack> PlaylistTracks { get; set; } = [];

        public override string ToString() => DisplayName;
    }
}
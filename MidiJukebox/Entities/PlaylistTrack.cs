using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace MidiJukebox.Entities
{
    public class PlaylistTrack
    {
        [Key]
        public int PlaylistMidiID { get; set; }

        public int PlaylistID { get; set; }
        public int TrackID { get; set; }
        public int Order { get; set; }

        [JsonIgnore]
        public virtual Playlist Playlist { get; set; }

        [JsonIgnore]
        public virtual Track Track { get; set; }

        public override string? ToString() => Track != null && Playlist != null ? $"'{Track}' from '{Playlist}'" : base.ToString();
    }
}
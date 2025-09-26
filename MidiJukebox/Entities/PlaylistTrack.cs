using System.ComponentModel.DataAnnotations;

namespace MidiJukebox.Entities
{
    public class PlaylistTrack
    {
        [Key]
        public int PlaylistMidiID { get; set; }

        public int PlaylistID { get; set; }
        public int TrackID { get; set; }
        public int Order { get; set; }

        public virtual Playlist Playlist { get; set; }
        public virtual Track Midi { get; set; }
    }
}
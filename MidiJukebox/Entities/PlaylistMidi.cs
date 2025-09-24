using System.ComponentModel.DataAnnotations;

namespace MidiJukebox.Entities
{
    public class PlaylistMidi
    {
        [Key]
        public int PlaylistMidiID { get; set; }

        public int PlaylistID { get; set; }
        public int MidiID { get; set; }
        public int Order { get; set; }

        public virtual Playlist Playlist { get; set; }
        public virtual Midi Midi { get; set; }
    }
}
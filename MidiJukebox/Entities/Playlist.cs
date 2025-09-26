using System.ComponentModel.DataAnnotations;

namespace MidiJukebox.Entities
{
    public class Playlist
    {
        [Key]
        public int PlaylistID { get; set; }

        public string Name { get; set; }

        public virtual IList<PlaylistTrack> PlaylistTracks { get; set; } = [];

        public override string ToString() => Name;
    }
}
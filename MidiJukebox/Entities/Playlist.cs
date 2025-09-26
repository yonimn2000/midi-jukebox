using System.ComponentModel.DataAnnotations;

namespace MidiJukebox.Entities
{
    public class Playlist
    {
        [Key]
        public int PlaylistID { get; set; }

        public string Name { get; set; }

        public virtual ICollection<PlaylistTrack> PlaylistTracks { get; set; } = new HashSet<PlaylistTrack>();
    }
}
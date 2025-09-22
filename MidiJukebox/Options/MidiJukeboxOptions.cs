namespace MidiJukebox.Options
{
    public class MidiJukeboxOptions
    {
        public string MidiFolder { get; set; }
        public Dictionary<int, string> MidiChannelRedirects { get; set; }
        public string MidiFallbackDevice { get; set; }
    }
}
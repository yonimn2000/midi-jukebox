namespace MidiJukebox.Options
{
    public class MidiJukeboxOptions
    {
        public string TrackFolder { get; set; }
        public List<MidiChannelRedirect> MidiChannelRedirects { get; set; }
        public string MidiFallbackDevice { get; set; }
    }

    public class MidiChannelRedirect
    {
        public int Channel { get; set; }
        public string Device { get; set; }
        public int? DelayMs { get; set; }
    }
}
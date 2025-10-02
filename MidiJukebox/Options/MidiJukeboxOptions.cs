namespace MidiJukebox.Options
{
    public class MidiJukeboxOptions
    {
        public string TrackFolder { get; set; }
        public Dictionary<string, Dictionary<int, int>> MidiDeviceChannelRedirects { get; set; }
        public string MidiFallbackDevice { get; set; }
    }
}
namespace MidiJukebox.Options
{
    public class MidiJukeboxOptions
    {
        public string MidiFolder { get; set; }
        public Dictionary<string, List<int>> MidiDeviceChannelRedirects { get; set; }
        public string MidiFallbackDevice { get; set; }
    }
}
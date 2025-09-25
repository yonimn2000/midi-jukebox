namespace MidiJukebox.Classes
{
    public static class Extensions
    {
        public static string ToDurationString(this int seconds) 
            => TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
    }
}
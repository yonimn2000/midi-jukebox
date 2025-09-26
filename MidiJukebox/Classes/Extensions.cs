namespace MidiJukebox.Classes
{
    public static class Extensions
    {
        public static string ToDurationString(this TimeSpan timeSpan)
            => timeSpan.ToString(timeSpan.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
    }
}
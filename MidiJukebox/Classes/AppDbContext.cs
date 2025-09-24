using Microsoft.EntityFrameworkCore;
using MidiJukebox.Entities;

namespace MidiJukebox.Classes
{
    public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
    {
        public DbSet<Midi> Midis { get; set; }
        public DbSet<Playlist> Playlists { get; set; }
        public DbSet<PlaylistMidi> PlaylistMidis { get; set; }

        protected override void OnConfiguring(DbContextOptionsBuilder options)
            => options.UseSqlite("Data Source=app.db");

        public override int SaveChanges()
        {
            var result = base.SaveChanges();
            Database.ExecuteSqlRaw("PRAGMA wal_checkpoint(TRUNCATE);");
            return result;
        }

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            var result = await base.SaveChangesAsync(cancellationToken);
            await Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", cancellationToken);
            return result;
        }
    }
}
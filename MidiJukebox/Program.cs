using Microsoft.EntityFrameworkCore;
using MidiJukebox.Classes;
using MidiJukebox.Components;
using MidiJukebox.Options;
using MidiJukebox.Services;
using MudBlazor.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddHttpContextAccessor();
builder.Services.AddMudServices();
builder.Services.Configure<MidiJukeboxOptions>(builder.Configuration.GetSection("MidiJukebox"));
builder.Services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")));
builder.Services.AddSingleton<MidiScanner>();
builder.Services.AddSingleton<MidiPlayer>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate(); // Automatically applies any pending migrations

    var player = scope.ServiceProvider.GetRequiredService<MidiScanner>();
    player.Scan();
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

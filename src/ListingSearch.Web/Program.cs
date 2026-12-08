var builder = WebApplication.CreateBuilder(args);

// Untracked per-machine/per-server secrets. Loaded last so it wins.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

builder.Services.AddRazorComponents();
builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapHealthChecks("/healthz");
app.MapRazorComponents<ListingSearch.Web.Components.App>();

app.Run();

public partial class Program;

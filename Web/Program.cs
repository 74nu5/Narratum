using Narratum.Web.Components;
using Narratum.Persistence;
using Narratum.Llm.DependencyInjection;
using Narratum.Llm.Configuration;
using Narratum.Web.Services;
using Narratum.Orchestration.Services;
using Narratum.Core;

using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add Blazor Server with Interactive Server Components
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Add Narratum Persistence (SQLite EF Core).
// A factory lets StoryRepository create a fresh, short-lived DbContext per operation,
// avoiding the pitfalls of a long-lived circuit-scoped context in Blazor Server.
// A scoped shim keeps other consumers (PersistenceService, startup EnsureCreated) working.
builder.Services.AddDbContextFactory<NarrativumDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("Narratum") ?? "Data Source=narratum.db"));
builder.Services.AddScoped<NarrativumDbContext>(sp =>
    sp.GetRequiredService<IDbContextFactory<NarrativumDbContext>>().CreateDbContext());

builder.Services.AddScoped<ISnapshotService, SnapshotService>();
builder.Services.AddScoped<IStoryRepository, StoryRepository>();
builder.Services.AddScoped<IUniverseRepository, UniverseRepository>();
builder.Services.AddScoped<IModelProfileRepository, ModelProfileRepository>();
builder.Services.AddScoped<IAppSettingsRepository, AppSettingsRepository>();
builder.Services.AddScoped<IStoryMemoryRepository, StoryMemoryRepository>();
builder.Services.AddScoped<PersistenceService>();

// Add Narratum LLM. Foundry Local stays the default local provider for bare model ids; LM Studio
// models (lmstudio:…) and Azure ones (azure:…) are routed to their own server.
var llmConfig = new LlmClientConfig
{
    Provider = LlmProviderType.FoundryLocal,
    DefaultModel = "phi-4-mini",
    LmStudio = builder.Configuration.GetSection("Narratum:LmStudio").Get<LmStudioConfig>() ?? new LmStudioConfig(),
};
builder.Services.AddNarratumLlm(llmConfig);

// Add Narratum Orchestration
builder.Services.AddScoped<FullOrchestrationService>();

// Add Web Services
builder.Services.AddScoped<StoryLibraryService>();
builder.Services.AddScoped<ModelSelectionService>();
builder.Services.AddSingleton(new ModelCatalogService(
    builder.Configuration.GetValue("Narratum:FoundryLocal:Enabled", defaultValue: true)));
builder.Services.AddSingleton<AzureFoundryState>();
builder.Services.AddSingleton(sp => new LmStudioState(sp.GetRequiredService<Narratum.Llm.LmStudio.ILmStudioCatalog>(), llmConfig.LmStudio));
builder.Services.AddScoped<ModelProfileService>();
builder.Services.AddScoped<StoryMemoryService>();
builder.Services.AddSingleton<TokenEstimator>();
builder.Services.AddSingleton<ImageStorageService>();
builder.Services.AddScoped<IModelResolver>(sp => sp.GetRequiredService<ModelSelectionService>());
builder.Services.AddScoped<IGenerationService, GenerationService>();
builder.Services.AddScoped<ExpertModeService>();
builder.Services.AddScoped<StoryExportService>();
builder.Services.AddScoped<UniverseService>();
builder.Services.AddScoped<UniverseBackfillService>();

var app = builder.Build();

// Apply EF Core migrations (baselines a legacy EnsureCreated database if needed).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<NarrativumDbContext>();
    db.InitializeNarratumDatabase();

    // Promote pre-universe stories into real universes so runs of one setting group together.
    await scope.ServiceProvider.GetRequiredService<UniverseBackfillService>().RunAsync();
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();

// Serve runtime-generated page images (written outside wwwroot) under /generated-images.
var imageStorage = app.Services.GetRequiredService<ImageStorageService>();
app.UseStaticFiles(new Microsoft.AspNetCore.Builder.StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(imageStorage.RootPath),
    RequestPath = ImageStorageService.RequestPath
});

app.UseAntiforgery();
app.MapStaticAssets();

// Story export — a plain endpoint so the browser downloads a file without JS interop.
app.MapGet("/export/{slotName}/markdown", async (
    string slotName, StoryExportService export, CancellationToken ct) =>
{
    var (fileName, markdown) = await export.ToMarkdownAsync(slotName, ct);
    return Results.File(System.Text.Encoding.UTF8.GetBytes(markdown), "text/markdown; charset=utf-8", fileName);
});

app.MapGet("/export/{slotName}/epub", async (
    string slotName, StoryExportService export, CancellationToken ct) =>
{
    var (fileName, content) = await export.ToEpubAsync(slotName, ct);
    return Results.File(content, "application/epub+zip", fileName);
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

// Exposed so WebApplicationFactory-based integration tests can boot the real
// DI container and verify the service graph (top-level statements otherwise
// generate an internal Program class).
public partial class Program { }

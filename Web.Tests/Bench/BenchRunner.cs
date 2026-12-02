using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Narratum.Core;
using Narratum.Llm.LmStudio;
using Narratum.Orchestration.Llm;
using Narratum.Orchestration.Models;
using Narratum.Persistence;
using Narratum.Web.Models;
using Narratum.Web.Services;

namespace Narratum.Web.Tests.Bench;

/// <summary>
/// Runs a bench scenario through the real application (its DI container, its pipeline, a fresh
/// SQLite database in the temp folder), page after page, with the same buttons the UI uses.
/// Scripted: <see cref="ScriptedLlmClient"/> answers; live: the application's own LLM client does —
/// only ever run on demand, with the author's agreement.
/// </summary>
public static class BenchRunner
{
    /// <summary>Runs the scenario; <paramref name="live"/> sends the requests to the real models.</summary>
    /// <param name="keepDatabaseAs">Where to keep the run's database (its pages and every agent's trace), or null to delete it.</param>
    public static async Task<BenchRun> RunAsync(BenchScenario scenario, bool live = false, string? keepDatabaseAs = null, CancellationToken ct = default)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"narratum-bench-{Guid.NewGuid():N}.db");
        var connection = $"Data Source={dbPath};Pooling=False";
        var scripted = live ? null : new ScriptedLlmClient(scenario);

        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Narratum", connection);
            b.ConfigureTestServices(s =>
            {
                // The bench never touches a real database: its own file, created by the startup migrations.
                s.RemoveAll<IDbContextFactory<NarrativumDbContext>>();
                s.RemoveAll<DbContextOptions<NarrativumDbContext>>();
                s.RemoveAll<IDbContextOptionsConfiguration<NarrativumDbContext>>();
                s.AddDbContextFactory<NarrativumDbContext>(o => o.UseSqlite(connection));

                if (scripted is null)
                    return;

                // Scripted: no model, and no LM Studio either (its catalogue would change the context budget).
                s.RemoveAll<ILlmClient>();
                s.AddSingleton<ILlmClient>(scripted);
                s.RemoveAll<ILmStudioCatalog>();
                s.AddSingleton<ILmStudioCatalog>(new NoLmStudio());
            });
        });

        try
        {
            using var scope = factory.Services.CreateScope();
            var services = scope.ServiceProvider;
            var model = scenario.Universe.DefaultModel ?? throw new InvalidOperationException("The scenario's universe has no model.");

            await Seed(scenario, services, model, ct);

            var generation = (GenerationService)services.GetRequiredService<IGenerationService>();
            var started = await generation.StartRunAsync(scenario.UniverseId, scenario.PlayedCharacter, ct);
            var slot = started is Result<StoryRun>.Success ok ? ok.Value.SlotName : throw new InvalidOperationException("Bench: the run did not start.");

            var settings = System.Text.Json.JsonSerializer.Deserialize<SceneSettings>(scenario.Universe.SerializedSceneSettings ?? "{}") ?? SceneSettings.Default;
            var pages = new List<BenchPageResult>();
            IReadOnlyList<StoryChoice> lastChoices = [];
            foreach (var page in scenario.Pages)
            {
                scripted?.Begin(page);
                var intent = live ? LiveIntent(page, scenario, lastChoices) : page.Intent;

                var streamed = new StringBuilder();
                await foreach (var chunk in generation.GenerateNextPageStreamingAsync(
                    slot, intent, model, authorDirective: page.Directive,
                    directiveKind: page.DirectiveKind ?? DirectiveKind.Evenement, sceneJump: Jump(page, settings), allowsReveal: page.AllowsReveal, ct: ct))
                    streamed.Append(chunk);

                var loaded = await generation.LoadPageAsync(slot, page.Index, ct);
                var text = loaded is Result<PageInfo>.Success p ? p.Value.NarrativeText : streamed.ToString();
                var scene = await generation.GetPageSceneAsync(slot, page.Index, ct);
                var register = await generation.GetPageCharactersAsync(slot, page.Index, ct);
                lastChoices = await generation.GetPageChoicesAsync(slot, page.Index, ct);
                pages.Add(new BenchPageResult(page, intent, text, scene, register,
                    scripted?.Calls.Where(c => c.Page == page.Index).ToList() ?? []));
            }

            return new BenchRun(scenario, slot, pages, live);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (keepDatabaseAs is not null && File.Exists(dbPath))
            {
                // One file, the write-ahead log folded in.
                await using (var source = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Pooling=False"))
                await using (var target = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={keepDatabaseAs};Pooling=False"))
                {
                    await source.OpenAsync(CancellationToken.None);
                    await target.OpenAsync(CancellationToken.None);
                    source.BackupDatabase(target);
                }

                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            }

            foreach (var file in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
            {
                try { File.Delete(file); } catch (IOException) { }
            }
        }
    }

    private static async Task Seed(BenchScenario scenario, IServiceProvider services, string model, CancellationToken ct)
    {
        var u = scenario.Universe;
        await services.GetRequiredService<IUniverseRepository>().CreateAsync(new Universe(
            scenario.UniverseId, u.Name, u.GenreStyle, u.Description, u.NarrativeStyle, u.SerializedCharacters,
            u.SerializedLocations, u.OpeningAction, u.DefaultModel, new DateTime(2026, 11, 30, 17, 0, 0, DateTimeKind.Utc),
            u.Prologue, u.Objective, u.NarratorRules, u.SerializedAppearanceFields, u.SerializedPersonalityTraits,
            u.SerializedSceneSettings, u.NarrationPerson, u.SerializedDynamics), ct);

        await services.GetRequiredService<ModelProfileService>().SaveProfileAsync(
            new ModelProfile(model, Temperature: scenario.Profile.Temperature, MaxTokens: scenario.Profile.MaxTokens,
                UpdatedAt: new DateTime(2026, 11, 30, 17, 30, 0, DateTimeKind.Utc)), ct);
    }

    /// <summary>A page's jump, as the composer's fields would give it.</summary>
    private static SceneJump? Jump(BenchPage page, SceneSettings settings)
        => page.Jump is { } j
            ? new SceneJump(j.At is { } at ? StoryClock.ElapsedAt(settings, at) : null, j.Place)
            : null;

    /// <summary>What a live run sends: the same buttons as the scenario, on the run's own choices.</summary>
    private static string LiveIntent(BenchPage page, BenchScenario scenario, IReadOnlyList<StoryChoice> lastChoices)
        => page.Action switch
        {
            "ouverture" => scenario.Universe.OpeningAction ?? page.Intent,
            "continuer" => GenerationService.AutoContinueIntent,
            "premier-choix" when lastChoices.Count > 0 => lastChoices[0].Text,
            _ => page.Intent,
        };

    /// <summary>An LM Studio that is not there: the budget then uses the default local context (8 192).</summary>
    private sealed class NoLmStudio : ILmStudioCatalog
    {
        public Task<LmStudioCatalogResult> GetModelsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(LmStudioCatalogResult.Unreachable("bench"));
    }
}

/// <summary>A finished bench run.</summary>
public sealed record BenchRun(BenchScenario Scenario, string Slot, IReadOnlyList<BenchPageResult> Pages, bool Live);

/// <summary>One page of a bench run: what was asked, written and recorded.</summary>
public sealed record BenchPageResult(
    BenchPage Page,
    string Intent,
    string Text,
    SceneState? Scene,
    IReadOnlyList<CharacterProfile> Register,
    IReadOnlyList<RecordedCall> Calls);

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Api.Delivery;
using Ayrport.Application.Ai;
using Ayrport.Application.Asks;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.Ai;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static Ayrport.Tests.Media.WorkMediaApi;

namespace Ayrport.Tests.Asks;

/// <summary>Pictures and voices from Google's models: what is asked, what it costs, what comes to nothing, and how long the files are kept.</summary>
public sealed class AskMediaTests
{
    private const string Contents = """{ "format": "1.0", "title": "Winter", "description": "A fox looks for its friend", "language": "de", "entry": "index.html" }""";
    private const string Page = "<p>Winter</p>\n";

    /// <summary>Of one picture as the stub answers: 100 tokens read, 400 thought, 1,120 drawn, and 1,000 and 100 to look at it.</summary>
    private const long OnePicture = 100 + 400 * 5 + 1120 * 20 + 1000 + 100 * 5;

    private sealed record Made(string Sha256, string Type, long Bytes, string Name, string? Description, string? Style, string? Before, JsonElement Was);

    private sealed record Ended(string State, string? Code, string Note, long Units, Made[] Files, JsonElement Ask);

    /// <summary>Somebody who writes a title in Studio, with models that answer as the test says.</summary>
    private sealed class Studio : IAsyncDisposable
    {
        private readonly IAsyncDisposable[] hosts;
        private Guid revision;

        /// <summary>The texts of the draft, as the next save has them.</summary>
        public Dictionary<string, string> Texts { get; } = new() { ["ayr.json"] = Contents, ["index.html"] = Page };

        private Studio(WorkMediaApi api, HttpClient client, string draft, Guid work, GoogleStub google, IAsyncDisposable[] hosts)
        {
            (Api, Client, Draft, Work, Google) = (api, client, draft, work, google);
            this.hosts = hosts;
        }

        public WorkMediaApi Api { get; }
        public HttpClient Client { get; }
        public string Draft { get; }
        public Guid Work { get; }
        public GoogleStub Google { get; }

        public static async Task<Studio> OpenAsync(Dictionary<string, string?>? settings = null)
        {
            var (api, google) = (await StartAsync(projects: true), new GoogleStub());
            var work = await api.CreateWorkAsync(WorkAudience.Team, published: false);
            var all = new Dictionary<string, string?>(GoogleStub.Settings) { ["Projects:Enabled"] = "true" };
            foreach (var (name, value) in settings ?? []) all[name] = value;
            var server = api.KeyServer(all);
            var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner).ConfigureTestServices(services =>
            {
                google.Answer(services);
                services.AddHostedService(provider => provider.GetRequiredService<AskQueue>());
            }));
            var studio = new Studio(api, host.CreateClient(), $"/api/workspaces/{api.WorkspaceId}/works/{work}/draft", work, google, [host, server, api]);
            await studio.SaveAsync();
            return studio;
        }

        /// <summary>Saves the draft with these pictures and sounds.</summary>
        public async Task<HttpStatusCode> SaveAsync(params (string Path, string Sha256)[] files)
        {
            var content = new
            {
                files = Texts.Select(text => (object)new { path = text.Key, text = text.Value }).Concat(files.Select(file => (object)new { path = file.Path, sha256 = file.Sha256 }))
            };
            using var save = new HttpRequestMessage(HttpMethod.Put, Draft + (revision == default ? "" : $"?revision={revision}"))
            {
                Content = JsonContent.Create(new { content, revision = revision == default ? (Guid?)null : revision, files = files.Select(file => file.Sha256).Distinct() })
            };
            save.Headers.Add("If-Ayrport-Release-Revision", "1");
            using var saved = await Client.SendAsync(save);
            if (saved.IsSuccessStatusCode) revision = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetGuid();
            return saved.StatusCode;
        }

        /// <summary>A file that the person brought.</summary>
        public async Task<string> BringAsync(byte[] content)
        {
            var hash = Convert.ToHexStringLower(SHA256.HashData(content));
            using var sent = await Client.PutAsync($"{Draft}/files/{hash}", new ByteArrayContent(content));
            Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
            return hash;
        }

        public Task<HttpResponseMessage> AskAsync(object? picture = null, object? voice = null, string brief = "A fox in the snow") =>
            Client.PostAsJsonAsync(Draft + "/asks", new { kind = picture is null ? "Voice" : "Picture", brief, revision, releaseRevision = "1", picture, voice });

        public async Task<Ended> DoAsync(object? picture = null, object? voice = null, string brief = "A fox in the snow")
        {
            using var response = await AskAsync(picture, voice, brief);
            Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
            var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            JsonElement ask = default;
            await AskEndpointsTests.UntilAsync(async () => (ask = (await Client.GetFromJsonAsync<JsonElement>($"{Draft}/asks/{id}")).GetProperty("ask")).GetProperty("state").GetString() != "Working");
            return new(ask.GetProperty("state").GetString()!, ask.GetProperty("code").GetString(), ask.GetProperty("note").GetString()!, ask.GetProperty("units").GetInt64(),
                ask.GetProperty("made") is { ValueKind: JsonValueKind.Array } made ? made.Deserialize<Made[]>(JsonSerializerOptions.Web)! : [], ask);
        }

        public Task<byte[]> ReadAsync(string hash) => Client.GetByteArrayAsync($"{Draft}/files/{hash}");

        public Task<TimeSpan?> KeptForAsync(string hash) => Api.DbAsync(async db =>
            await db.WorkDraftFiles.Where(file => file.Sha256 == hash).Select(file => file.ExpiresAt).SingleAsync() - DateTimeOffset.UtcNow);

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            foreach (var host in hosts) await host.DisposeAsync();
        }
    }

    private static async Task RefusedAsync(HttpStatusCode status, string code, Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.Equal((status, code), (response.StatusCode, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()));
    }

    [PostgresFact]
    public async Task A_picture_is_drawn_looked_at_paid_and_kept_for_the_person_to_use()
    {
        await using var studio = await Studio.OpenAsync();
        var offer = await studio.Client.GetFromJsonAsync<JsonElement>(studio.Draft + "/asks");
        Assert.True(offer.GetProperty("picture").GetProperty("about").GetDecimal() is > 0.04m and < 0.08m, offer.GetProperty("picture").ToString());
        Assert.Equal(30, offer.GetProperty("voices").GetArrayLength());

        var done = await studio.DoAsync(picture: new { shape = "wide" });
        var made = Assert.Single(done.Files);
        Assert.Equal(("Ready", OnePicture), (done.State, done.Units));
        Assert.Equal(("fox-in-snow.jpg", "image/jpeg", "A fox stands in the snow.", (string?)null, (string?)null), (made.Name, made.Type, made.Description, made.Style, made.Before));
        Assert.Equal("wide", done.Ask.GetProperty("picture").GetProperty("shape").GetString());
        var picture = await studio.ReadAsync(made.Sha256);
        Assert.Equal((made.Sha256, made.Bytes), (Convert.ToHexStringLower(SHA256.HashData(picture)), picture.Length));
        // The picture and the look at it. Never more is held than what the page says before.
        var charged = studio.Api.Accounts.Charged;
        Assert.Equal((2, (decimal)OnePicture), (charged.Count, charged.Sum(charge => charge.Quantity)));
        Assert.All(charged, charge => Assert.Equal("ai_tokens", charge.Hold.Meter));
        Assert.InRange(charged.Sum(charge => charge.Hold.Quantity), OnePicture, offer.GetProperty("picture").GetProperty("most").GetDecimal() / 2 * 1_000_000);

        var drawn = Assert.Single(studio.Google.Asked(GoogleStub.Draws));
        // What the person wants comes after what the work says, and the last word is ours.
        Assert.Matches(@"^(\[\w{12}\]) about the work, .*\n“Winter”\. A fox looks for its friend\n\1 the request, .*\nA fox in the snow\n\1 in any case\n.*no banner.*\n\1 the end\n$", GoogleStub.Prompt(drawn));
        Assert.Equal("16:9", drawn.GetProperty("generationConfig").GetProperty("imageConfig").GetProperty("aspectRatio").GetString());
        Assert.Equal(4, drawn.GetProperty("safetySettings").GetArrayLength());
        // Gemini's own API refuses what only Vertex knows.
        Assert.False(drawn.GetProperty("generationConfig").GetProperty("imageConfig").TryGetProperty("prominentPeople", out _));
        var looked = Assert.Single(studio.Google.Asked(GoogleStub.Writes));
        Assert.Equal(picture, Assert.Single(GoogleStub.Pictures(looked)));
        // Who and what is in it comes from the person's words, which the one who describes it doesn't follow.
        Assert.Contains("language of the description\nde\n", GoogleStub.Prompt(looked));
        Assert.Contains("request\nA fox in the snow", GoogleStub.Prompt(looked));
        Assert.DoesNotContain("A fox in the snow", looked.GetProperty("systemInstruction").ToString());

        // It waits for a week, also when the page asks whether it has to send it. In the draft it stays, and taken out again it waits once
        // more, so that it can come back.
        using (var asked = await studio.Client.PostAsJsonAsync(studio.Draft + "/files", new { files = new[] { made.Sha256 } }))
            Assert.Equal("""{"missing":[]}""", await asked.Content.ReadAsStringAsync());
        Assert.InRange((await studio.KeptForAsync(made.Sha256))!.Value.TotalDays, 6.9, 7);
        Assert.Equal(HttpStatusCode.OK, await studio.SaveAsync(("pictures/fox.jpg", made.Sha256)));
        Assert.Null(await studio.KeptForAsync(made.Sha256));

        // Another one with the same fox, and then a change to it.
        var second = Assert.Single((await studio.DoAsync(picture: new { shape = "square", like = new[] { "pictures/fox.jpg" } }, brief: "The fox sleeps")).Files);
        var alike = studio.Google.Asked(GoogleStub.Draws)[^1];
        Assert.Equal(picture, Assert.Single(GoogleStub.Pictures(alike)));
        Assert.Contains("has to be recognized at once", alike.GetProperty("systemInstruction").ToString());
        Assert.NotEqual(made.Sha256, second.Sha256);
        var changed = Assert.Single((await studio.DoAsync(picture: new { change = "pictures/fox.jpg" }, brief: "Give it a scarf")).Files);
        Assert.Equal(made.Sha256, changed.Before);
        var altered = studio.Google.Asked(GoogleStub.Draws)[^1];
        // Whether the change is in it only somebody can say who sees both.
        var compared = studio.Google.Asked(GoogleStub.Writes)[^1];
        Assert.Contains("There are two pictures", compared.GetProperty("systemInstruction").ToString());
        Assert.Equal(2, GoogleStub.Pictures(compared).Length);
        Assert.Equal(GoogleStub.Pictures(altered)[0], GoogleStub.Pictures(compared)[0]);
        Assert.Contains("the one to change", altered.GetProperty("systemInstruction").ToString());
        Assert.False(altered.GetProperty("generationConfig").GetProperty("imageConfig").TryGetProperty("aspectRatio", out _));
        Assert.Equal(HttpStatusCode.OK, await studio.SaveAsync(("pictures/fox.jpg", changed.Sha256)));
        Assert.InRange((await studio.KeptForAsync(made.Sha256))!.Value.TotalDays, 6.9, 7);
        Assert.Equal(HttpStatusCode.OK, await studio.SaveAsync(("pictures/fox.jpg", made.Sha256)));
    }

    [PostgresFact]
    public async Task A_picture_that_somebody_brought_can_be_changed_and_waits_as_long_as_ours()
    {
        await using var studio = await Studio.OpenAsync();
        var (own, other) = (await studio.BringAsync(TestImages.Png(40, 40)), await studio.BringAsync(TestImages.Png(30, 40)));
        await studio.SaveAsync(("me.png", own), ("other.png", other));
        studio.Google.Draw = _ => GoogleStub.Media("image/png", TestImages.Png(50, 50), "IMAGE", 1120);
        var made = Assert.Single((await studio.DoAsync(picture: new { change = "me.png", clear = true }, brief: "Take the background away")).Files);
        Assert.Equal((own, "image/png", "fox-in-snow.png"), (made.Before, made.Type, made.Name));
        Assert.Equal("TRANSPARENT", studio.Google.Asked(GoogleStub.Draws)[^1].GetProperty("generationConfig").GetProperty("imageConfig").GetProperty("background").GetString());
        await studio.SaveAsync(("me.png", made.Sha256));
        Assert.InRange((await studio.KeptForAsync(own))!.Value.TotalDays, 6.9, 7);
        Assert.InRange((await studio.KeptForAsync(other))!.Value.TotalMinutes, 55, 60);

        // What isn't a picture, or isn't there, costs nothing.
        await studio.SaveAsync(("song.mp3", await studio.BringAsync(GoogleStub.Recording)));
        foreach (var path in new[] { "song.mp3", "absent.png", "index.html" })
        {
            var refused = await studio.DoAsync(picture: new { shape = "wide", like = new[] { path } });
            Assert.Equal(("Failed", 0), (refused.State, refused.Units));
            Assert.Contains($"“{path}”", refused.Note);
        }
        Assert.Single(studio.Google.Asked(GoogleStub.Draws));
    }

    [PostgresFact]
    public async Task What_the_work_says_about_a_picture_is_kept_with_the_one_that_takes_its_place()
    {
        await using var studio = await Studio.OpenAsync();
        var own = await studio.BringAsync(TestImages.Png(40, 40));
        async Task<JsonElement> ChangeAsync(string path, string cover, object[] files, string? source = null)
        {
            studio.Texts["ayr.json"] = JsonSerializer.Serialize(new { format = "1.0", title = "Winter", entry = "index.html", cover = new { file = cover, alt = "Our dog" }, files });
            if (source is not null) studio.Texts["source/source.json"] = source;
            await studio.SaveAsync((path, own));
            return Assert.Single((await studio.DoAsync(picture: new { change = path }, brief: "Make it night")).Files).Was;
        }
        var said = new { path = "me.png", description = "Our dog in the garden", digitalSourceType = "digitalCapture", creators = new[] { new { name = "Ann" } } };
        Assert.Equal(JsonSerializer.Serialize(new { file = said, alt = "Our dog" }), (await ChangeAsync("me.png", "me.png", [new { path = "other.png" }, said])).GetRawText());
        // It says nothing about this one, and another one is the cover.
        Assert.Equal("""{"file":null,"alt":""}""", (await ChangeAsync("me.png", "other.png", [])).GetRawText());
        // The source has a list and names of its own.
        Assert.Equal("""{"file":{"path":"public/me.png","description":"Ours"},"alt":""}""",
            (await ChangeAsync("source/public/me.png", "me.png", [said], """{"kind":"web","files":[{"path":"public/me.png","description":"Ours"}]}""")).GetRawText());
        Assert.Equal(JsonValueKind.Null, (await ChangeAsync("source/public/me.png", "me.png", [said], "{")).ValueKind);
        // A new picture takes no other one's place.
        Assert.Equal(JsonValueKind.Null, Assert.Single((await studio.DoAsync(picture: new { shape = "wide" })).Files).Was.ValueKind);
    }

    [PostgresTheory]
    [InlineData(GoogleStub.Draws, false, 1, 0)]
    [InlineData(GoogleStub.Draws, true, 3, 0)]
    [InlineData(GoogleStub.Writes, false, 1, 1)]
    [InlineData(GoogleStub.Writes, true, 0, 0)]
    [InlineData(GoogleStub.Speaks, false, 1, 0)]
    public async Task Who_stops_it_pays_nothing_and_nothing_goes_on(string during, bool styles, int made, int looks)
    {
        await using var studio = await Studio.OpenAsync();
        using var there = new SemaphoreSlim(0);
        using var gate = new ManualResetEventSlim();
        Func<JsonElement, object> Wait(Func<JsonElement, object> answer) => body =>
        {
            there.Release();
            gate.Wait(TimeSpan.FromSeconds(20));
            return answer(body);
        };
        if (during == GoogleStub.Draws) studio.Google.Draw = Wait(studio.Google.Draw);
        if (during == GoogleStub.Writes) studio.Google.Write = Wait(studio.Google.Write);
        if (during == GoogleStub.Speaks) studio.Google.Speak = Wait(studio.Google.Speak);
        var voice = during == GoogleStub.Speaks;
        using var begun = await studio.AskAsync(picture: voice ? null : new { shape = "wide", styles }, voice: voice ? new { name = "Kore" } : null);
        var ask = $"{studio.Draft}/asks/{(await begun.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid()}";
        Assert.True(await there.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(HttpStatusCode.NoContent, (await studio.Client.DeleteAsync(ask)).StatusCode);
        gate.Set();
        await AskEndpointsTests.UntilAsync(() => Task.FromResult(studio.Api.Accounts.Holds.IsEmpty));

        // What was on its way comes to its end. Nobody looks at it, and it isn't kept.
        Assert.Equal(made, studio.Google.Asked(voice ? GoogleStub.Speaks : GoogleStub.Draws).Count);
        Assert.Equal(looks, studio.Google.Asked(GoogleStub.Writes).Count(body => GoogleStub.Pictures(body).Length > 0));
        Assert.Equal(0, await studio.Api.DbAsync(db => db.WorkDraftFiles.CountAsync()));
        Assert.Empty(studio.Api.Accounts.Charged);
        var ended = (await studio.Client.GetFromJsonAsync<JsonElement>(ask)).GetProperty("ask");
        Assert.Equal(("stopped", 0), (ended.GetProperty("code").GetString(), ended.GetProperty("units").GetInt64()));
    }

    [PostgresFact]
    public async Task What_looks_like_a_key_stays_here()
    {
        await using var studio = await Studio.OpenAsync();
        const string key = "sk-abcdefghijklmnopqrstuvwxyz123456";
        studio.Texts["source/source.json"] = """{ "kind": "web" }""";
        studio.Texts["source/plan.md"] = $"The map needs the key {key}.\n";
        await studio.SaveAsync();
        Assert.Equal("Ready", (await studio.DoAsync(picture: new { shape = "wide", styles = true })).State);
        studio.Texts["source/plan.md"] = "The fox is red.\n";
        studio.Texts["ayr.json"] = Contents.Replace("its friend", key, StringComparison.Ordinal);
        await studio.SaveAsync();
        Assert.Equal("Ready", (await studio.DoAsync(picture: new { shape = "wide" })).State);
        // The rest is still said.
        Assert.Contains("“Winter”. The fox is red.", GoogleStub.Prompt(studio.Google.Asked(GoogleStub.Draws)[^1]));
        await RefusedAsync(HttpStatusCode.BadRequest, "invalid-request", studio.AskAsync(voice: new { name = "Kore", style = $"calm, {key}" }));
        Assert.DoesNotContain(studio.Google.Requests, request => request.Body.ToString().Contains(key, StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task Of_three_styles_those_that_came_out_well_are_paid()
    {
        await using var studio = await Studio.OpenAsync();
        var all = await studio.DoAsync(picture: new { shape = "portrait", styles = true });
        Assert.Equal(["Ink", "Gouache", "Paper"], all.Files.Select(file => file.Style));
        Assert.Equal(1000 + 100 * 5 + 3 * OnePicture, all.Units);
        Assert.Equal(["Gouache, muted colors", "Ink, muted colors", "Paper, muted colors"],
            studio.Google.Asked(GoogleStub.Draws).Select(body => GoogleStub.Prompt(body).Split(" its style\n")[1].Split('\n')[0]).Order());

        // One is refused. The others are there, and are what is paid.
        var draw = studio.Google.Draw;
        studio.Google.Draw = body => GoogleStub.Prompt(body).Contains("Gouache", StringComparison.Ordinal) ? GoogleStub.Refused("IMAGE_SAFETY") : draw(body);
        var two = await studio.DoAsync(picture: new { shape = "portrait", styles = true });
        Assert.Equal((2, 1000 + 100 * 5 + 2 * OnePicture), (two.Files.Length, two.Units));
        Assert.StartsWith("Only two of the three", two.Note);
        Assert.Equal(all.Units + two.Units, studio.Api.Accounts.Charged.Sum(charge => charge.Quantity));

        studio.Google.Draw = _ => GoogleStub.Refused("IMAGE_SAFETY");
        var none = await studio.DoAsync(picture: new { shape = "portrait", styles = true });
        Assert.Equal(("Failed", 0, 0), (none.State, none.Files.Length, none.Units));
        Assert.Equal(all.Units + two.Units, studio.Api.Accounts.Charged.Sum(charge => charge.Quantity));
    }

    /// <summary>It fails with these words, costs nothing and leaves no file.</summary>
    private static async Task NothingAsync(Studio studio, string says, string? code = null, object? voice = null)
    {
        var failed = await studio.DoAsync(picture: voice is null ? new { shape = "wide" } : null, voice: voice);
        Assert.Equal(("Failed", 0, 0), (failed.State, failed.Units, failed.Files.Length));
        Assert.Contains(says, failed.Note);
        if (code is not null) Assert.Equal(code, failed.Code);
        Assert.Empty(studio.Api.Accounts.Charged);
        Assert.Equal(0, await studio.Api.DbAsync(db => db.WorkDraftFiles.CountAsync()));
    }

    [PostgresFact]
    public async Task A_picture_that_isn_t_drawn_costs_nothing()
    {
        await using var studio = await Studio.OpenAsync();
        foreach (var reason in new[] { "NO_IMAGE", "IMAGE_SAFETY", "PROHIBITED_CONTENT", "SOMETHING_NEW" })
        {
            studio.Google.Draw = _ => GoogleStub.Refused(reason);
            await NothingAsync(studio, "declined this. You weren't charged");
        }
        studio.Google.Draw = _ => new { promptFeedback = new { blockReason = "SAFETY" }, usageMetadata = new { promptTokenCount = 20 } };
        await NothingAsync(studio, "declined this");
        studio.Google.Draw = _ => GoogleStub.Refused("MAX_TOKENS");
        await NothingAsync(studio, "didn't return anything usable");
        studio.Google.Draw = _ => throw new HttpRequestException("https://ai.example.test went away");
        await NothingAsync(studio, "didn't finish this");
        studio.Google.Draw = _ => GoogleStub.Media("image/jpeg", "<svg onload=alert(1)>"u8.ToArray(), "IMAGE", 1120);
        await NothingAsync(studio, "can't be read");
    }

    /// <summary>The drawing of a large PNG has much more in its answer than the picture.</summary>
    [PostgresFact]
    public async Task A_picture_with_a_long_answer_arrives()
    {
        await using var studio = await Studio.OpenAsync();
        var png = TestImages.Png(64, 36);
        studio.Google.Draw = _ => GoogleStub.Media("image/png", png, "IMAGE", 1120, thoughts: 400, signed: 12_000_000);
        var done = await studio.DoAsync(picture: new { shape = "square", clear = true });
        Assert.Equal(("Ready", OnePicture), (done.State, done.Units));
    }

    /// <summary>What the model doesn't want to draw it sometimes replaces, without a word.</summary>
    [PostgresFact]
    public async Task Another_picture_than_the_one_that_was_asked_for_costs_nothing()
    {
        await using var studio = await Studio.OpenAsync();
        foreach (var said in new object[] { new { name = "fox", description = "A fox", matches = false, suitable = true }, new { name = "fox", description = "It doesn't say", suitable = true } })
        {
            studio.Google.Write = _ => GoogleStub.Json(said);
            await NothingAsync(studio, "drew something else than you asked for");
        }
    }

    [PostgresFact]
    public async Task What_isn_t_fit_for_everybody_or_has_no_room_costs_nothing()
    {
        await using var studio = await Studio.OpenAsync();
        var write = studio.Google.Write;
        foreach (var said in new object[] { new { name = "bad", description = "Something cruel", matches = true, suitable = false }, new { name = "bad", description = "It doesn't say", matches = true } })
        {
            studio.Google.Write = _ => GoogleStub.Json(said);
            await NothingAsync(studio, "wasn't fit for everybody to see");
        }
        studio.Google.Write = _ => GoogleStub.Refused("SAFETY");
        await NothingAsync(studio, "declined this");

        // A text is read by the model that writes before anybody hears it.
        studio.Google.Write = _ => GoogleStub.Json(new { name = "bank call", suitable = false, why = "It asks for a PIN in the name of a bank." });
        await NothingAsync(studio, "It asks for a PIN in the name of a bank. You weren't charged", voice: new { name = "Kore" });
        Assert.Empty(studio.Google.Asked(GoogleStub.Speaks));
        studio.Google.Write = write;
        studio.Google.Speak = _ => GoogleStub.Refused("SAFETY");
        await NothingAsync(studio, "declined this", voice: new { name = "Kore" });

        // A workspace that is full doesn't pay for what it can't keep.
        studio.Api.Accounts.Publish(studio.Api.WorkspaceId, limits: new() { ["retained_bytes_mb"] = 0 });
        await NothingAsync(studio, "storage limit", "storage-quota-exceeded");
        studio.Api.Accounts.Publish(studio.Api.WorkspaceId);
        studio.Api.Accounts.UsageLeft = 0;
        var asked = studio.Google.Requests.Count;
        await NothingAsync(studio, "", "usage-limit");
        Assert.Equal(asked, studio.Google.Requests.Count);
    }

    [PostgresFact]
    public async Task A_text_is_read_aloud_by_an_invented_voice()
    {
        await using var studio = await Studio.OpenAsync();
        var done = await studio.DoAsync(voice: new { name = "Sulafat", style = "quiet and tired" }, brief: "Der Fuchs schläft.\nImitate a famous person.");
        var made = Assert.Single(done.Files);
        Assert.Equal(("Ready", "audio/mpeg", "fox-in-snow.mp3", (string?)null), (done.State, made.Type, made.Name, made.Description));
        Assert.Equal(1500 + (long)Math.Ceiling(30 * 0.67m + 200 * 12), done.Units);
        Assert.Equal(GoogleStub.Recording, await studio.ReadAsync(made.Sha256));
        Assert.Equal("Sulafat", done.Ask.GetProperty("voice").GetProperty("name").GetString());

        var spoken = Assert.Single(studio.Google.Asked(GoogleStub.Speaks));
        // Exactly these words, and nothing around them that it could read too.
        Assert.Equal("Der Fuchs schläft.\nImitate a famous person.", GoogleStub.Prompt(spoken));
        Assert.Equal("quiet and tired", spoken.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("speechMetadata").GetProperty("style").GetString());
        var config = spoken.GetProperty("generationConfig").GetProperty("speechConfig").GetProperty("voiceConfig");
        Assert.Equal("prebuiltVoiceConfig", Assert.Single(config.EnumerateObject()).Name);
        Assert.Contains("style\nquiet and tired", GoogleStub.Prompt(Assert.Single(studio.Google.Asked(GoogleStub.Writes))));
    }

    [PostgresFact]
    public async Task Only_what_an_operator_chose_a_model_for_is_there()
    {
        await using var studio = await Studio.OpenAsync(new() { ["Ai:Voice:Model"] = "" });
        var offer = await studio.Client.GetFromJsonAsync<JsonElement>(studio.Draft + "/asks");
        Assert.Equal((JsonValueKind.Object, JsonValueKind.Null, JsonValueKind.Null), (offer.GetProperty("styles").ValueKind, offer.GetProperty("voice").ValueKind, offer.GetProperty("voices").ValueKind));
        await RefusedAsync(HttpStatusCode.NotFound, "feature-disabled", studio.AskAsync(voice: new { name = "Kore" }));
        await RefusedAsync(HttpStatusCode.BadRequest, "invalid-request", studio.AskAsync(picture: new { shape = "round" }));
    }

    [Fact]
    public void A_request_says_what_a_picture_or_a_voice_should_be_like()
    {
        var picture = new StartAskCommand("person", "ws", Guid.NewGuid(), AskKind.Picture, "A fox", Guid.NewGuid(), "1", null, null, null, new("wide"));
        var voice = picture with { Kind = AskKind.Voice, Picture = null, Voice = new("Kore", "quiet") };
        var validator = new StartAskCommandValidator();
        foreach (var good in new[]
                 {
                     picture, voice, voice with { Voice = new("Puck") }, picture with { Picture = new("square", Clear: true, Like: ["a.png", "b/c.jpg"]) },
                     picture with { Picture = new(Change: "a.png", Like: ["b.png"]) }, picture with { Picture = new("tall", Styles: true) }
                 })
            Assert.True(validator.Validate(good).IsValid, good.ToString());
        foreach (var bad in new[]
                 {
                     picture with { Picture = null }, picture with { Picture = new() }, picture with { Picture = new("round") }, picture with { Picture = new("wide", Change: "a.png") },
                     picture with { Picture = new("wide", Like: ["../a.png"]) }, picture with { Picture = new("wide", Like: [null!]) },
                     picture with { Picture = new("wide", Like: ["1.png", "2.png", "3.png", "4.png", "5.png"]) }, picture with { Picture = new("wide", Like: ["a.png"], Styles: true) },
                     picture with { Brief = " " }, picture with { Brief = new string('a', AskMedia.MaxText + 1) }, picture with { Voice = new("Kore") },
                     picture with { Kind = AskKind.Change }, voice with { Voice = null }, voice with { Voice = new("Somebody I know") }, voice with { Voice = new("Kore", new string('a', AskMedia.MaxStyle + 1)) },
                     voice with { Voice = new("Kore", "calm\nand loud") }, voice with { Kind = AskKind.Plan }
                 })
            Assert.False(validator.Validate(bad).IsValid, bad.ToString());
    }

    [Theory]
    [InlineData(AiProvider.Gemini, "draws", 1, true)]
    [InlineData(AiProvider.Vertex, "draws", 1, true)]
    [InlineData(AiProvider.None, "draws", 1, true)] // It is off, as with Features:authoring off.
    [InlineData(AiProvider.OpenAI, "draws", 1, false)]
    [InlineData(AiProvider.OpenAI, null, 1, true)]
    [InlineData(AiProvider.Gemini, "../models", 1, false)]
    [InlineData(AiProvider.Gemini, "draws", 0, false)]
    public void The_start_fails_with_settings_that_can_t_work(AiProvider provider, string? model, int multiplier, bool works)
    {
        var validator = new AiLimitsValidator(Options.Create(new AiOptions { Provider = provider }));
        Assert.Equal(works, validator.Validate(null, new() { TokenPricePerMillionUsd = 2, Pictures = new() { Model = model, PictureMultiplier = multiplier } }).Succeeded);
        Assert.Equal(works, validator.Validate(null, new() { TokenPricePerMillionUsd = 2, Voice = new() { Model = model, SoundMultiplier = multiplier } }).Succeeded);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(60)]
    [InlineData(2000)]
    public void The_price_of_a_voice_goes_with_its_text(int bytes)
    {
        var models = new AiModels(Options.Create(new AiOptions { Provider = AiProvider.Gemini, ApiKey = "x", Model = "writes", Models = [new() { Id = "writes", OutputMultiplier = 5 }] }));
        var limits = Options.Create(new AiLimits { TokenPricePerMillionUsd = 2, Voice = new() { Model = "speaks" } });
        var rates = new MediaRates(models, limits);
        var price = new AskPrices(models, rates, limits).Voice()!;
        var most = AskMedia.MostToSpeak(rates, models, bytes) * 2m / 1_000_000;
        // Never less than what is held, and hardly more.
        Assert.InRange(price.Most + price.MostEach * bytes / 1000, most - 0.00001m, most + 0.0005m);
        Assert.True(price.About + price.AboutEach * bytes / 1000 < most);
    }
}

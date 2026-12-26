using System.Text.Json;
using Ayrport.Application.GameServices;

namespace Ayrport.Tests.GameServices;

public sealed class GamePreferencesValidationTests
{
    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"audio\":{\"music\":0.5}}")]
    [InlineData("{\"audio\":[1,2]}")]
    [InlineData("{\"musicVolume\":1e400}")]
    [InlineData("{\"musicVolume\":0.2,\"musicVolume\":0.8}")]
    [InlineData("{\"../volume\":1}")]
    [InlineData("{\"volume\\n\":1}")]
    [InlineData("{\"__proto__\":null}")]
    [InlineData("{\"constructor\":null}")]
    [InlineData("{\"prototype\":null}")]
    public void Invalid_shapes_numbers_names_and_duplicate_keys_are_rejected(string json)
    {
        var error = Assert.Throws<GameServiceException>(() => GamePreferences.ValidatePatch(JsonSerializer.Deserialize<JsonElement>(json)));
        Assert.Equal("invalid-preferences", error.Code);
    }

    [Fact]
    public void Scalar_values_and_reset_are_supported_with_key_string_and_UTF8_bounds()
    {
        var patch = GamePreferences.ValidatePatch(JsonSerializer.SerializeToElement(new
        { musicVolume = 0.4, muted = false, language = "en", brightness = (double?)null }));
        Assert.Equal(4, patch.Count);
        foreach (var invalid in new object[] {
            new Dictionary<string, object> { [new string('k', 33)] = 1 },
            new { label = new string('a', 129) },
            Enumerable.Range(0, 33).ToDictionary(i => "key" + i, i => (object)i),
            Enumerable.Range(0, 10).ToDictionary(i => "key" + i, i => (object)new string('界', 128)) })
            Assert.Throws<GameServiceException>(() => GamePreferences.ValidatePatch(JsonSerializer.SerializeToElement(invalid)));
    }
}

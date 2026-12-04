using CairnPlayback;
using Xunit;

/// <summary>
/// Which ModState entries a replay tries to put back: only live models. Cards copied into the map point history are
/// the run's record of itself, which the replay writes again (Downfall tape ATG47Z09J41Q, a resume record with 24 of them).
/// </summary>
public class ModStatePointerTests
{
    [Theory]
    [InlineData("/modifiers/0")]
    [InlineData("/players/0/relics/3")]
    [InlineData("/players/1/deck/12")]
    [InlineData("/players/0/deck/4/enchantment")]
    public void LiveModels(string pointer) => Assert.True(ModStateReplay.IsLivePointer(pointer));

    [Theory]
    [InlineData("/map_point_history/0/1/player_stats/0/card_choices/0/card")]
    [InlineData("/map_point_history/0/6/player_stats/0/cards_removed/0")]
    [InlineData("/players/0/deck")]
    [InlineData("/players/0/potions/1")]
    [InlineData("/modifiers/x")]
    public void NotLiveModels(string pointer) => Assert.False(ModStateReplay.IsLivePointer(pointer));
}

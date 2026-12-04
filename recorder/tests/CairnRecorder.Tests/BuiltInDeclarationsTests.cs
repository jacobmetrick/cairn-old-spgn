using SpgnWriter;
using Xunit;

/// <summary>The recorder's built-in declarations for popular mods with no "spgn" key yet (src/CairnRecorder/ModDeclarations.json).</summary>
public class BuiltInDeclarationsTests
{
    private static string Shipped()
    {
        using var stream = typeof(BuiltInDeclarationsTests).Assembly.GetManifestResourceStream("ModDeclarations.json")!;
        return new StreamReader(stream).ReadToEnd();
    }

    [Fact]
    public void ShippedListDeclaresDownfallsPrismaticOptionOnly()
    {
        var declared = DeclaredConfig.FromBuiltIn(Shipped());
        // Mods with only asks for their authors declare nothing.
        Assert.Equal(new[] { "Downfall" }, declared.Keys);
        Assert.Equal(new[] { "PrismaticOption" }, declared["Downfall"]);
    }

    [Fact]
    public void AManifestWithAnSpgnKeyWinsEvenWhenEmpty()
    {
        Assert.True(DeclaredConfig.HasSpgnKey("""{ "id": "Downfall", "spgn": {} }""", "Downfall"));
        Assert.Null(DeclaredConfig.FromManifest("""{ "id": "Downfall", "spgn": {} }""", "Downfall"));
        Assert.False(DeclaredConfig.HasSpgnKey("""{ "id": "Downfall", "version": "0.1.28" }""", "Downfall"));
        Assert.False(DeclaredConfig.HasSpgnKey("""{ "id": "Other", "spgn": {} }""", "Downfall"));
    }
}

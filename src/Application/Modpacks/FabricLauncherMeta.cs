namespace RedeNerd.Application.Modpacks;

/// <summary>
/// Options for the loader catalogue: the metadata roots it consults.
/// Tests point these at a loopback origin; production points them upstream.
/// RECONSTRUÍDO (CHECKPOINT 4, causa #2): separação original reposta.
/// A variante e6bb (f196631320.java) continha a classe ModLoaderCatalogue
/// duplicada por contaminação do carve; a Catalogue canônica vive em
/// ModLoaderCatalogue.cs (abd05cea, com os nested Fabric*/Quilt*/JsonOptions
/// e ModLoaderLog). Aqui resta somente o tipo top-level próprio deste arquivo.
/// Usings não utilizados removidos (eram da classe duplicada).
/// </summary>
public sealed class ModLoaderRegistryOptions
{
    public static readonly string SectionName = "ModLoaderRegistry";

    public string FabricMetaUrl { get; set; } = "https://meta.fabricmc.net";

    public string QuiltMetaUrl { get; set; } = "https://meta.quiltmc.org";

    public string ForgeMavenUrl { get; set; } = "https://maven.minecraftforge.net";

    public string NeoForgeMavenUrl { get; set; } = "https://maven.neoforged.net";

    public string MavenCentralUrl { get; set; } = "https://repo1.maven.org/maven2";
}

/// <summary>Player-facing labels of the Town player menu tabs. The stable tab ids live in <see cref="TownMenuTabIds"/>.</summary>
public static class TownPlayerMenuLabels
{
    public static string For(string tabId) => tabId switch
    {
        TownMenuTabIds.Inventory => "Inventario",
        TownMenuTabIds.Attributes => "Atributos",
        TownMenuTabIds.Abilities => "Habilidades",
        TownMenuTabIds.Options => "Opciones",
        _ => tabId
    };
}

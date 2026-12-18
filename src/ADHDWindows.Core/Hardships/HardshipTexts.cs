using ADHDWindows.Core.Data;

namespace ADHDWindows.Core.Hardships;

/// <summary>Названия и описания усложнений. У комбо они собираются из частей.</summary>
public static class HardshipTexts
{
    public static string HardshipTitle(this TextCatalog texts, HardshipInfo info) => info.IsCombo
        ? texts.Get("hardships.combo.pair", string.Join(" + ", info.Parts.Select(texts.HardshipTitle)))
        : texts.Get($"hardships.{info.Id}.title");

    public static string HardshipText(this TextCatalog texts, HardshipInfo info) => info.IsCombo
        ? string.Join(" ", info.Parts.Select(texts.HardshipText))
        : texts.Get($"hardships.{info.Id}.text");
}

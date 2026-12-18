using ADHDWindows.App.Design;
using ADHDWindows.Core.Data;

namespace ADHDWindows.App.Stats;

/// <summary>Подтверждение сброса прогресса.</summary>
internal sealed class ResetWindow(TextCatalog texts)
    : ConfirmWindow(texts, "reset", "warning", PixelButtonKind.Danger, texts.Get("reset.text"));

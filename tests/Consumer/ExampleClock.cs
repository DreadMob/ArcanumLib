using ArcanumLib.Blocks.Clock;
using Vintagestory.API.Client;

// Register this class in place of BlockEntityClock for a clock with custom translations.
public sealed class ExampleClock : BlockEntityClock
{
    protected override GuiDialog CreateSettingsDialog(ICoreClientAPI capi, ClockSettingsData data)
        => new GuiDialogClock(Pos, capi, data, "arcanumexample:");
}

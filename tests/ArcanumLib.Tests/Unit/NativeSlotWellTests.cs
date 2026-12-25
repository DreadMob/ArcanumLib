using System;
using System.Reflection;
using System.Runtime.InteropServices;
using ArcanumLib.Gui.Controls;
using ArcanumLib.Gui.Theme;
using System.IO;
using Cairo;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Xunit;

namespace ArcanumLib.Tests.Unit;

public class NativeSlotWellTests
{
    public class GuiStub : DispatchProxy
    {
        public int Uploads;
        public int Deletes;
        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m?.Name == "LoadCairoTexture") { Uploads++; return 1; }
            if (m?.Name == "DeleteTexture") { Deletes++; return null; }
            return null;
        }
    }
    public class ClientStub : DispatchProxy
    {
        public IGuiAPI Gui = null!;
        protected override object? Invoke(MethodInfo? m, object?[]? args) => m?.Name == "get_Gui" ? Gui : null;
    }

    private static (ICoreClientAPI Api, GuiStub Gui) CreateClient()
    {
        var gui = DispatchProxy.Create<IGuiAPI, GuiStub>();
        var api = DispatchProxy.Create<ICoreClientAPI, ClientStub>();
        ((ClientStub)(object)api).Gui = gui;
        return (api, (GuiStub)(object)gui);
    }

    private static void SetupCairo()
    {
        if (OperatingSystem.IsLinux())
            try { NativeLibrary.SetDllImportResolver(typeof(ImageSurface).Assembly, (name, _, _) =>
                name.Contains("cairo") ? NativeLibrary.Load("libcairo.so.2") : IntPtr.Zero); }
            catch (InvalidOperationException) { }
    }

    [Fact]
    public void FittedBackingMatchesActualNativeSlotPixelForPixel()
    {
        SetupCairo();
        var (api, gui) = CreateClient();
        float prior = RuntimeEnv.GUIScale;
        RuntimeEnv.GUIScale = 1;
        try
        {
            byte[]? expected = null;
            var id = GuiElementItemSlotGridBase.DrawSlotBackground(api,48,48,
                GuiStyle.DialogSlotBackColor,GuiStyle.DialogSlotFrontColor, native =>
                {
                    using var s = (ImageSurface)native.GetTarget();
                    s.Flush();
                    expected = s.Data;
                });
            api.Gui.DeleteTexture(id);
            using var result = new ImageSurface(Format.Argb32,48,48);
            using var ctx = new Context(result);
            GuiElementSlotWell.PaintNative(api,ctx,0,0,48,48);
            result.Flush();
            Assert.NotNull(expected);
            Assert.Equal(expected,result.Data);
            Assert.Equal(gui.Uploads,gui.Deletes);
        }
        finally { RuntimeEnv.GUIScale = prior; }
    }

    [Fact]
    public void UsesCurrentVanillaPaletteAndKeepsNonStandardCellBounds()
    {
        SetupCairo();
        var (api, gui) = CreateClient();
        var oldBack = GuiStyle.DialogSlotBackColor;
        var oldFront = GuiStyle.DialogSlotFrontColor;
        float prior = RuntimeEnv.GUIScale;
        RuntimeEnv.GUIScale = 1;
        try
        {
            using var native = new ImageSurface(Format.Argb32,122,76);
            using var ctx = new Context(native);
            GuiElementSlotWell.PaintNative(api,ctx,4,6,54,56);
            int firstUploads = gui.Uploads;
            GuiElementSlotWell.PaintNative(api,ctx,64,6,54,56); // repeat same raster
            Assert.Equal(firstUploads,gui.Uploads);
            native.Flush();
            var light = native.Data;
            Assert.Equal(0,light[3]); // untouched outside the rect
            Assert.NotEqual(0,light[30*native.Stride+30*4+3]);
            // The helper follows the real game's current theme (e.g. a dark theme).
            GuiStyle.DialogSlotBackColor = new[] { .16,.13,.10,1.0 };
            GuiStyle.DialogSlotFrontColor = new[] { .08,.06,.04,1.0 };
            using var dark = new ImageSurface(Format.Argb32,122,76);
            using var darkCtx = new Context(dark);
            GuiElementSlotWell.PaintNative(api,darkCtx,4,6,54,56);
            dark.Flush();
            int index = 30*dark.Stride+30*4;
            Assert.True(dark.Data[index+2] < light[index+2]);
            Assert.Equal(0,dark.Data[3]);
            Assert.Equal(gui.Uploads,gui.Deletes);
        }
        finally
        {
            GuiStyle.DialogSlotBackColor=oldBack;GuiStyle.DialogSlotFrontColor=oldFront;RuntimeEnv.GUIScale=prior;
        }
    }

    [Fact]
    public void NativeComparisonPreviewWhenRequested()
    {
        string? output = Environment.GetEnvironmentVariable("NATIVE_SLOT_PREVIEW");
        if (string.IsNullOrWhiteSpace(output)) return;
        SetupCairo();
        var (api,_) = CreateClient();
        var oldBack=GuiStyle.DialogSlotBackColor;
        var oldFront=GuiStyle.DialogSlotFrontColor;
        float prior=RuntimeEnv.GUIScale;
        RuntimeEnv.GUIScale=1;
        try
        {
            using var sheet=new ImageSurface(Format.Argb32,780,390);
            using var ctx=new Context(sheet);
            ctx.SetSourceRGB(.14,.115,.085);ctx.Paint();
            void Text(string text,double x,double y,double size=14)
            {
                ctx.SelectFontFace("sans-serif",FontSlant.Normal,FontWeight.Normal);
                ctx.SetFontSize(size);ctx.SetSourceRGB(.94,.88,.77);
                ctx.MoveTo(x,y);ctx.ShowText(text);
            }
            Text("СТОЙКА НОСИТЕЛЕЙ · НАТИВНАЯ CAIRO-КОМПОЗИЦИЯ",20,25,17);
            Text("48×48 px · одинаковые подписи и состояние · не скриншот игрового клиента",20,47,12);
            Text("ДО · свой светлый well",20,79,15);
            Text("ПОСЛЕ · ванильный слот",282,79,15);
            Text("ВАНИЛЬ · тёмная палитра*",544,79,15);
            void Old(double x,double y)
            {
                double w=48,h=48,r=1.5;
                ArcanumGuiTheme.FillRoundedRectVerticalGradient(ctx,x,y,w,h,r,RGBA.From(0xef,0xd2,0xaf,1.0),RGBA.From(0xcf,0xa8,0x7f,1.0));
                ArcanumGuiTheme.StrokeRoundedRect(ctx,x+.5,y+.5,w-1,h-1,r,RGBA.From(0x8e,0x64,0x41,1.0),1);
                ArcanumGuiTheme.StrokeRoundedRect(ctx,x+2,y+2,w-4,h-4,r,RGBA.From(0xff,0xe9,0xca,.60),.8);
            }
            void Label(double x,double y,string label,bool selected)
            {
                ctx.SetSourceRGB(selected ? .38 : .20,selected ? .27 : .16,selected ? .13 : .11);
                ctx.Rectangle(x,y,156,30);ctx.Fill();
                ctx.SetSourceRGB(.61,.44,.25);ctx.LineWidth=1;ctx.Rectangle(x+.5,y+.5,155,29);ctx.Stroke();
                Text(label,x+8,y+20,12);
            }
            // Neutral, clearly illustrative record symbol; it is not a model render.
            void Carrier(double x,double y)
            {
                ctx.SetSourceRGB(.10,.10,.10);ctx.Arc(x+24,y+24,15,0,Math.PI*2);ctx.Fill();
                ctx.SetSourceRGB(.42,.34,.24);ctx.LineWidth=1;ctx.Arc(x+24,y+24,11,0,Math.PI*2);ctx.Stroke();
                ctx.SetSourceRGB(.62,.36,.18);ctx.Arc(x+24,y+24,5.5,0,Math.PI*2);ctx.Fill();
                ctx.SetSourceRGB(.12,.09,.06);ctx.Arc(x+24,y+24,1.5,0,Math.PI*2);ctx.Fill();
            }
            for(int column=0;column<3;column++)
            {
                if(column==2)
                {
                    GuiStyle.DialogSlotBackColor=new[]{.16,.13,.10,1.0};
                    GuiStyle.DialogSlotFrontColor=new[]{.08,.06,.04,1.0};
                }
                double x=20+column*262;
                for(int row=0;row<3;row++)
                {
                    double y=99+row*68;
                    if(column==0)Old(x,y); else GuiElementSlotWell.PaintNative(api,ctx,x,y,48,48);
                    if(row>=1)Carrier(x,y);
                    Label(x+60,y+9,row==0?"1. Пусто":row==1?"2. Носитель":"3. Выбрано",row==2);
                }
            }
            Text("Условная иконка носителя для сравнения подложки. Логика выбора и рендер предмета сохранены.",20,337,12);
            Text("* Тёмный вариант только при соответствующей палитре GuiStyle клиента; глобальные цвета не изменяются.",20,361,11);
            sheet.WriteToPng(output);
        }
        finally
        {
            GuiStyle.DialogSlotBackColor=oldBack;GuiStyle.DialogSlotFrontColor=oldFront;RuntimeEnv.GUIScale=prior;
        }
    }
}

using System.Drawing;
using Engine.Cli;
using Engine.Rendering;

namespace Driftloom;

public static partial class Session
{
    static Color Ink => Color.FromArgb(21,30,61);
    static Color Sun => Color.FromArgb(255,204,111);
    static Color Silk => Color.FromArgb(255,248,225);
    static Color Sea => Color.FromArgb(128,233,208);
    static Color Shade => Color.FromArgb(228,21,30,61);

    public static readonly UiProfile<Loom,Intent> Ui = new(Data("ui"), Canvas, Bind, (_,input)=>input)
    {
        Actions = new("menuUp","menuDown","less","more","accept"),
        Languages = new("en"),
        DrawElement = Paint
    };

    static string Hint(Loom game)
    {
        float d = -game.P.Z;
        if (game.S.Map) return "map";
        if (game.S.Required == 2) return "gate";
        if (game.Pieces.Any(p=>p.Kind=="guard" && p.Info.Alert==1)) return "chase";
        if (d < 11) return "jump";
        if (game.Pieces.Any(p=>p.Kind=="rail" && p.Info.Active)) return "wait";
        if (game.Pieces.Any(p=>p.Kind=="rail" && p.Body.Enabled && p.P.X==0 &&
            d >= -p.P.Z-12 && d <= -p.P.Z+p.Size.Z/2)) return "cross";
        if (game.S.Selected != null && game.Get(game.S.Selected).P.X != 0) return "selected";
        if (game.Pieces.Any(p=>game.Eligible(p) && p.P.X != 0)) return "candidate";
        if (game.Level.Stage >= 2 && d >= 29 && d < 50) return "ferry";
        if (game.Level.Stage >= 2 && d >= 50 && d < 63) return "watch";
        return "light";
    }

    static void Bind(Loom game, UiLayout ui)
    {
        var s = game.S;
        var t = game.T;
        ui.ChangeLanguage((ui.InitialLanguage=="ko") ^ t.Korean ? "ko" : "en");
        foreach (var item in ui.Elements)
            if (item.Kind == "text") ui.Set(item.Name, visible:false);
        void Label(string id, string key, params TextValue[] args) => ui.Set(id, ui.Translate(key,args));
        if (game.Level.Stage == 0)
        {
            Label("chapter","chapter");
            Label("brand","brand");
            Label("tagline","tagline");
            if (t.Continue==1) Label("start","start");
            else Label("start","continued",new TextValue("n",t.Continue));
        }
        else if (game.Finished)
        {
            Label("ending","ending");
            Label("score","score",new TextValue("n",t.Extra));
            Label("returns","returns",new("falls",t.Falls),new("caught",t.Caught));
            Label("exit","exit");
        }
        else if (s.Paused)
        {
            Label("pauseTitle","pauseTitle");
            Label("row0","resume");
            Label("row1","restart");
            Label("row2","volume",new TextValue("n",t.Volume));
            Label("row3","speed",new TextValue("n",t.Speed));
            Label("row4",t.Invert ? "inverted" : "normal");
            Label("row5","language");
            Label("pauseHelp","pauseHelp");
        }
        else
        {
            Label("area",Loom.Rooms[game.Level.Stage]);
            Label("tally","tally",new("light",s.Required),new("reels",s.Extra));
            Label("hint",Hint(game));
            Label("controls",t.Pad ? "pad" : "keys");
        }
        if (t.Warning) Label("warning","warning");
    }

    static bool Paint(Frame2D frame, UiElement e)
    {
        if (e.Name == "canvas") return true;
        if (e.Kind != "text") return false;
        (int size, bool bold) = e.Name switch
        {
            "brand" => (54,true), "start" => (21,true), "area" => (19,true), "hint" => (18,true),
            "pauseTitle" => (29,true), "ending" => (32,true),
            "chapter" or "controls" or "pauseHelp" => (16,false),
            "returns" => (19,false), "warning" => (17,false), "exit" => (20,false),
            "tally" or "tagline" => (18,false), _ => (21,false)
        };
        var color = e.Name switch
        {
            "chapter" or "area" or "ending" or "pauseTitle" => Sun,
            "start" or "exit" => Ink, "pauseHelp" or "score" or "controls" => Sea, _ => Silk
        };
        frame.Text(e.Text, e.Bounds, "Malgun Gothic", size, color, bold);
        return true;
    }

    static void Overlay(Loom game, Frame2D frame)
    {
        void Band(int x,int y,int w,int h,Color tint) => frame.Rectangle(new(x,y,w,h),tint);
        if (!game.Playing)
        {
            Band(47,110,424,320,Shade);
            Band(47,110,8,320,Sun);
            for (int i=0;i<3;i++) Band(77+i*20,126,12,4,i==1 ? Sea : Sun);
            Band(84,337,350,52,Sun);
            Band(84,394,350,2,Sea);
        }
        else if (game.S.Paused)
        {
            Band(0,0,960,540,Color.FromArgb(120,10,17,44));
            Band(227,48,506,444,Ink);
            Band(227,48,506,5,Sun);
            Band(260,131+46*game.S.Menu,440,41,Color.FromArgb(52,92,119));
            Band(260,131+46*game.S.Menu,6,41,Sun);
        }
        else
        {
            Band(20,19,246,46,Shade);
            Band(20,19,6,46,Sun);
            Band(680,19,260,46,Shade);
            Band(934,19,6,46,Sea);
            Band(24,434,912,91,Shade);
            Band(65,478,830,1,Color.FromArgb(69,90,111));
        }
        if (game.T.Warning) Band(155,372,650,40,Color.DarkRed);
    }
}

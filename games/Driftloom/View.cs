using Engine.ThreeD;
using System.Numerics;

namespace Driftloom;

public sealed partial class Loom
{
    const int Blue = 0x27355D, Violet = 0x515681, Pearl = 0xFFF0C6, Coral = 0xF16253;
    const int Gold = 0xFFBA45, Teal = 0x278A94, Ice = 0x65F6DE;
    static readonly Mesh3D Round = Mesh3D.Column(12);
    static readonly Mesh3D Peak = Mesh3D.Column(6, .03f);
    static readonly Mesh3D Box = Mesh3D.Box;
    static readonly Mesh3D Gem = Mesh3D.Diamond;

    readonly struct Paint(IRenderer3D view)
    {
        public void Shape(Mesh3D shape, Vector3 at, Vector3 size, int tint, float yaw=0,
            float roll=0, bool lit=true, float pitch=0)
        {
            Matrix4x4 model = Matrix4x4.CreateScale(size);
            if (pitch!=0) model *= Matrix4x4.CreateRotationX(pitch);
            if (roll!=0) model *= Matrix4x4.CreateRotationZ(roll);
            if (yaw!=0) model *= Matrix4x4.CreateRotationY(yaw);
            view.Draw(shape,model*Matrix4x4.CreateTranslation(at),tint,lit);
        }
        public void Block(Vector3 at, Vector3 scale, int tint) => Shape(Box,at,scale,tint);
    }

    public void Draw(IRenderer3D view)
    {
        float time = Now / 30f;
        var camera = Playing ? Camera() :
            new Camera3D(new(1.45f,2.25f,4.25f),new(-1.03f,1.12f,0),Vector3.UnitY,.91f);
        if (S.Map)
        {
            var center = new Vector3(0,0,-Level.Length*.5f);
            camera = new(center+new Vector3(-Level.Length*.49f,Level.Length*.62f,0),center,-Vector3.UnitX);
        }
        view.TimeSeconds = time;
        view.Ambient = .58f;
        view.FogDensity = S.Map ? .002f : Level.Fog;
        view.Begin(camera,Level.Sky,Level.Mist);
        view.Material = new(.16f,.02f,0,0);
        Paint brush = new(view);
        if (!S.Map) Horizon(brush);
        if (!Playing)
        {
            brush.Shape(Round,new(.35f,-.65f,0),new(5,1.25f,5),Blue);
            brush.Shape(Round,new(.35f,-.04f,0),new(5.05f,.1f,5.05f),Gold);
            brush.Shape(Round,new(.35f,.03f,0),new(4.9f,.09f,4.9f),Teal);
            for (int i=0;i<10;i++)
            {
                float angle = i * .58f;
                brush.Shape(Gem,new(.35f+1.95f*MathF.Sin(angle),.085f,1.95f*MathF.Cos(angle)),
                    new(.23f,.04f,.27f),Pearl,angle);
            }
            Weaver(brush,new(.22f,.08f,0),1.33f,3.05f,true);
            for (int i=0;i<(Finished ? 6 : 3);i++)
            {
                float x = i*.58f-1.85f;
                brush.Shape(Gem,new(x,2.8f+.23f*MathF.Sin(i),-1.4f),new(.32f,.62f,.32f),Gold,.72f,lit:false);
            }
            if (Finished)
                for (int i=0;i<9;i++)
                    brush.Block(new(-1.5f+i*.64f,.046f,-3.1f),new(.63f,.10f,8),i%2==0 ? Gold : Coral);
            return;
        }
        foreach (var p in Pieces)
        {
            if (!p.Body.Enabled || p.Kind=="hero") continue;
            if (!S.Map && Vector3.DistanceSquared(p.P,P) > 45*45 && p.Size.Z < 30) continue;
            switch (p.Kind)
            {
                case "floor": Deck(brush,p); break;
                case "wall":
                    brush.Block(p.P,p.Size,Violet);
                    brush.Block(p.P+new Vector3(0,p.Size.Y/2,0),new(p.Size.X+.12f,.08f,p.Size.Z+.12f),Gold);
                    brush.Block(p.P,new(p.Size.X+.05f,.23f,p.Size.Z+.05f),Blue);
                    break;
                case "crate":
                    brush.Block(p.P,p.Size,0xAC5646);
                    brush.Block(p.P,new(p.Size.X+.05f,.25f,p.Size.Z+.05f),Gold);
                    brush.Block(p.P,new(.19f,p.Size.Y+.04f,p.Size.Z+.04f),Pearl);
                    break;
                case "boat": case "rail": Shuttle(brush,p,time); break;
                case "guard": Watcher(brush,p,time); break;
                case "spike":
                    brush.Block(p.P,p.Size,p.Info.Alert==1 ? Gold : 0x86366B);
                    for (int x=0; x<p.Size.X; x++)
                    {
                        float h = p.Info.Alert==2 ? 1.1f : .16f;
                        brush.Shape(Peak,p.P+new Vector3(x-p.Size.X/2+.5f,.13f+h/2,0),
                            new(.86f,h,.86f),p.Info.Alert==1 ? Pearl : Coral);
                    }
                    break;
                case "thread": case "reel": Prize(brush,p,time); break;
                case "gate":
                    int arch = S.Required==2 ? Gold : Violet;
                    foreach (int sign in new[]{-1,1})
                        brush.Block(p.P+new Vector3(1.48f*sign,1,0),new(.5f,4,.68f),arch);
                    brush.Block(p.P+new Vector3(0,3.04f,0),new(4.2f,.4f,.87f),arch);
                    for (int i=0;i<2;i++)
                        brush.Shape(Gem,p.P+new Vector3(i-.5f,2.4f,0),new(.5f,.82f,.5f),S.Required>i ? Gold : Blue);
                    break;
            }
        }
        if (Space.Raycast(P,new(0,-15,0),"solid") is { } ground)
        {
            var foot = ground.Point + new Vector3(0,.019f,0);
            brush.Shape(Round,foot,new(.99f,.015f,.99f),S.Grounded ? Blue : Pearl,lit:false);
            if (!S.Grounded) brush.Shape(Round,foot+Vector3.UnitY*.012f,new(.75f,.012f,.75f),Blue,lit:false);
        }
        // At hugging distance the opaque head would fill the whole view.
        if (Vector3.DistanceSquared(camera.Position,Focus) > 2.56f)
            Weaver(brush,P-new Vector3(0,.8f,0),1,-S.Facing*MathF.Tau/FullTurn,false);
        Bits(brush,S.Spark,(float)S.Burst.Remaining(Now)/18,Gold,1);
        Bits(brush,P-new Vector3(0,.72f,0),(float)S.Dust.Remaining(Now)/10,Pearl,.3f);
    }

    void Horizon(Paint b)
    {
        // Off-route floating bobbins, cloud banks and thread tails.
        for (int i=0;i<16;i++)
        {
            float x = (i%2==0 ? 1 : -1)*(16+(i*17)%19);
            float z = (int)MathF.Floor(P.Z/12)*12+(i/2-4)*12;
            float y = (i*7)%13-9;
            var point = new Vector3(x,y,z);
            b.Shape(Peak,point,new(7,12,7),Violet,.4f,MathF.PI);
            b.Shape(Round,point+new Vector3(0,5.96f,0),new(7,.28f,7),i%3==0 ? Gold : Teal);
            b.Shape(Gem,point+new Vector3(0,7,0),new(1.1f,2,1.1f),Pearl);
            if (i%2==0) b.Block(point-new Vector3(0,6,0),new(.2f,12,.2f),Coral);
        }
        for (int i=0;i<18;i++)
        {
            float a = i*2.4f;
            var p = new Vector3(23*MathF.Sin(a),i%4==0 ? 3 : -8-i%4,26*MathF.Cos(a)+P.Z);
            b.Shape(Round,p,new(13,1.1f,6),Level.Mist,lit:false);
            b.Shape(Round,p+new Vector3(2,1,-.3f),new(6,1.5f,4),Pearl,lit:false);
        }
    }

    void Deck(Paint b,Piece p)
    {
        var (w,h,d) = (p.Size.X,p.Size.Y,p.Size.Z);
        var top = p.P+Vector3.UnitY*(h/2);
        b.Block(p.P,p.Size,Blue);
        int surface = Level.Stage switch { 1=>0x458A91, 2=>0x33768C, _=>0x665688 };
        b.Block(top,new(w,.025f,d),surface);
        b.Block(top-new Vector3(0,.29f,0),new(w+.08f,.21f,d+.08f),Gold);
        foreach (var sign in new[]{-1,1})
        {
            b.Block(top+new Vector3(sign*(w/2-.25f),.02f,0),new(.22f,.025f,d),Ice);
            b.Block(top+new Vector3(0,.02f,sign*(d/2-.16f)),new(w-.8f,.03f,.18f),Pearl);
        }
        for (float z=1;z<d;z+=2)
            b.Shape(Gem,top+new Vector3(0,.025f,z-d/2),new(.24f,.03f,.62f),Gold,lit:false);
    }

    void Shuttle(Paint b,Piece p,float t)
    {
        var center = p.P;
        var edge = p.Size.X/2;
        bool selected = S.Selected==p.Id, can = Eligible(p);
        int tint = p.Kind=="boat" ? Gold : selected ? Ice : Coral;
        b.Block(center,p.Size,tint);
        for (int j=-2;j<=2;j++)
            b.Block(center+new Vector3(0,.405f,j),new(edge*1.8f,.04f,.32f),Blue);
        for (int sign=-1;sign<=1;sign+=2)
        {
            var corner = center+new Vector3(edge*sign,0,0);
            b.Shape(Gem,corner,new(1.2f,.77f,2.2f),tint);
            if (selected)
            {
                b.Block(corner+Vector3.UnitY,new(.21f,2.3f,1.4f),Ice);
                b.Block(corner+new Vector3(-.35f*sign,2.12f,0),new(.9f,.26f,1.4f),Ice);
            }
        }
        if (can)
        {
            var tip = center+new Vector3(0,1.7f+.17f*MathF.Cos(t*4),0);
            b.Shape(Peak,tip,new(.84f,1,.84f),selected ? Ice : Gold,0,MathF.PI,false);
            b.Shape(Round,tip+new Vector3(0,.64f,0),new(.85f,.14f,.85f),Pearl,lit:false);
        }
    }

    static void Prize(Paint b,Piece p,float t)
    {
        var a = p.P+Vector3.UnitY*(.3f+.18f*MathF.Sin(t*3));
        if (p.Kind=="thread")
        {
            b.Shape(Gem,a,new(.85f,1.56f,.85f),Gold,t*2);
            b.Shape(Gem,a,new(.48f,1.16f,.48f),Pearl,t*2+.76f,lit:false);
            b.Shape(Round,a,new(1.12f,.09f,1.12f),Pearl,lit:false);
        }
        else
        {
            b.Shape(Round,a,new(.79f,.94f,.79f),Ice);
            foreach (int i in new[]{-1,1})
                b.Shape(Round,a+Vector3.UnitY*.46f*i,new(1.1f,.16f,1.1f),Coral);
            b.Shape(Round,a,new(.42f,1.34f,.42f),Pearl);
        }
    }

    static void Watcher(Paint b,Piece p,float t)
    {
        float yaw = p.Info.Alert==2 ? .16f*p.Info.Phase : MathF.Atan2(p.Info.Aim.X-p.P.X,p.Info.Aim.Z-p.P.Z);
        if (p.Info.Alert==0) yaw = 0;
        var a = p.P+Vector3.UnitY*(.22f+.12f*MathF.Sin(t*3));
        var dir = new Vector3(MathF.Sin(yaw),0,MathF.Cos(yaw));
        b.Shape(Gem,a,new(1.86f,2.1f,1.86f),Blue,yaw);
        b.Shape(Round,a,new(1.69f,.23f,1.69f),p.Info.Alert==1 ? Coral : Gold);
        b.Shape(Round,a+dir*.77f,new(.76f,.34f,.76f),Pearl,yaw,pitch:1.57f);
        b.Shape(Round,a+dir*.95f,new(.44f,.1f,.44f),Coral,yaw,lit:false,pitch:1.57f);
        if (p.Info.Alert>0) b.Shape(Gem,a+Vector3.UnitY*1.38f,new(.4f,.95f,.4f),Coral,lit:false);
    }

    void Weaver(Paint b,Vector3 p,float scale,float yaw,bool portrait)
    {
        float swing = S.Steps*.51f;
        bool jumping = !S.Grounded && !portrait;
        float stride = jumping ? .22f : MathF.Sin(swing)*.18f;
        var transform = Matrix4x4.CreateRotationY(yaw);
        void Part(Mesh3D shape,Vector3 local,Vector3 extent,int tint,float roll=0,float pitch=0)
            => b.Shape(shape,p+Vector3.Transform(local,transform)*scale,extent*scale,tint,yaw,roll,true,pitch);
        Part(Round,new(0,.63f,0),new(.8f,.72f,.64f),Blue);
        Part(Box,new(0,1.14f,0),new(.83f,.68f,.74f),Pearl);
        Part(Box,new(0,1.15f,-.37f),new(.68f,.45f,.11f),Blue);
        for (int sign=-1;sign<=1;sign+=2)
        {
            Part(Box,new(.18f*sign,.21f,sign*stride),new(.26f,.39f,.34f),Coral,0,stride*sign);
            Part(Box,new(.41f*sign,.61f,-sign*stride),new(.18f,.42f,.22f),Pearl,sign*.21f,-sign*stride);
            float lean = jumping ? .96f : .17f;
            Part(Box,new(.25f*sign,1.71f,lean*.22f),new(.18f,.71f,.21f),Pearl,-sign*.2f,lean);
            Part(Box,new(.25f*sign,1.74f,lean*.22f-.09f),new(.09f,.51f,.05f),Coral,-sign*.2f,lean);
            Part(Box,new(.16f*sign,1.18f,-.432f),new(.085f,.15f,.05f),Ice);
        }
        Part(Box,new(0,.87f,0),new(.95f,.18f,.84f),Coral);
        Part(Gem,new(0,.86f,-.45f),new(.24f,.27f,.08f),Gold);
        Part(Box,new(.2f,.74f,.68f),new(.24f,.12f,.94f),Coral,.16f,jumping ? -.26f : .36f);
        Part(Gem,new(0,1.14f,.39f),new(.26f,.35f,.12f),Gold);
    }

    static void Bits(Paint b,Vector3 origin,float life,int tint,float height)
    {
        if (life<=0) return;
        for (int i=0;i<9;i++)
        {
            float a = i*.698f;
            var dir = new Vector3(MathF.Sin(a),height*life*3,MathF.Cos(a));
            b.Shape(Gem,origin+dir*(1-life)*1.6f,new Vector3(life*.26f),tint,a,lit:false);
        }
    }
}

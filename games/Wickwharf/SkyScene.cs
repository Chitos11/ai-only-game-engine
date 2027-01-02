using System.Numerics;
using Engine.Models;
using Engine.ThreeD;

namespace Wickwharf;

internal static class Pier
{
    static readonly Camera3D Eye = new(new(0,19,11.5f),new(0,0,.58f),Vector3.UnitY,.57f);

    public static void Draw(Harbour game, IRenderer3D r)
    {
        var s = game.State;
        float time = (float)game.Tick / game.TickRate;
        float swing = s.Walking ? MathF.Sin(time*15) : 0;
        float hurt = s.Stun > 0 ? MathF.Sin(time*39) : 0;
        float bob = .054f*Math.Abs(swing) + Math.Abs(hurt)*.15f;
        r.CullBackFaces = true;
        r.ShadowDistance = game.Rules.Shadow;
        r.SunDirection = new(-.67f,1,.38f);
        r.Ambient = .59f;
        r.TimeSeconds = time;
        r.Begin(Eye,0x529dc5,0xd5fdff);
        foreach (var e in game.World.Entities)
        {
            var p = e.Get<Place>();
            float x = p.X*.01f, z = p.Z*.01f;
            void Draw(string name, string model, Matrix4x4 matrix)
            {
                using var group = r.Group(entity:e.Id, name:name);
                r.DrawModel(Program.Models[model], matrix);
            }
            switch (p.Role)
            {
                case "start":
                    var suit = e.Get<Boots>();
                    var body = Matrix4x4.CreateRotationZ(.21f*hurt) *
                        Matrix4x4.CreateRotationY(s.Facing*.58f) * At(s.X*.01f,bob,s.Z*.01f);
                    Draw("coat",p.Model,body);
                    foreach (int d in new[] {-1,1})
                    {
                        Draw("foot",suit.Foot,At(d*.17f,Math.Max(0,d*swing*.12f),d*swing*.17f)*body);
                        float tilt = s.Carry < 0 ? .48f : 2.68f - (s.Lower > 0 ? (10-s.Lower)*.19f : 0);
                        Draw("wing",suit.Wing,Matrix4x4.CreateRotationX(d*swing*.46f) *
                            Matrix4x4.CreateRotationZ(d*tilt) * At(d*.36f,.69f,.018f)*body);
                    }
                    break;
                case "crab":
                    var crab = At(s.Crab*.01f,.046f*Math.Abs(MathF.Sin(time*12)),z);
                    Draw("shell",p.Model,crab);
                    foreach (int d in new[] {-1,1})
                        Draw("claw",e.Get<Pincers>().Arm,Matrix4x4.CreateScale(d,1,1) *
                            Matrix4x4.CreateRotationZ(d*(.16f+.3f*MathF.Sin(time*11)) + .45f*hurt) *
                            At(d*.41f,.52f,.19f)*crab);
                    break;
                case "lamp":
                    int i = Array.IndexOf(game.Lamps,p);
                    var slot = new Vector3(game.Pad.X*.01f + (i is 0 or 3 ? -1.64f : 1.64f),
                                           .04f,game.Pad.Z*.01f + (i < 2 ? -.46f : .46f));
                    if (s.Carry == i)
                    {
                        float t = s.Lower > 0 ? (10-s.Lower)*.1f : 0;
                        var pos = Vector3.Lerp(new(s.X*.01f,1.72f+bob,s.Z*.01f),slot,t);
                        pos.Y += 1.06f*MathF.Sin(t*MathF.PI);
                        Draw("carried",p.Model,Matrix4x4.CreateScale(1-.24f*t)*Matrix4x4.CreateTranslation(pos));
                    }
                    else if ((s.Delivered & 1 << i) == 0)
                        Draw("waiting",p.Model,Matrix4x4.CreateScale(1.2f)*At(x,p.Y+.07f+.067f*MathF.Sin(i+time*3),z));
                    else
                        Draw("lit",p.Model,Matrix4x4.CreateScale(.76f)*Matrix4x4.CreateTranslation(slot));
                    break;
                case "bases":
                    foreach (var lamp in game.Lamps) Draw("stand",p.Model,At(lamp.X*.01f,0,lamp.Z*.01f));
                    break;
                case "boards":
                    var set = e.Get<Boards>();
                    string[] wood = [p.Model,set.Sun,set.Sand,set.Oak];
                    for (int row = 0; row < 20; row++)
                    for (int col = 0; col < 4; col++)
                        Draw("plank",wood[(row*7+col*3+row/3)%4],
                            Matrix4x4.CreateScale(4.68f,1,.5f)*At(x+(col-1.5f)*4.68f,.01f,z+(row-9.5f)*.5f));
                    break;
                case "pairs":
                    foreach (int side in new[] {-1,1})
                    foreach (int end in new[] {-1,1})
                        Draw("rope",p.Model,At(side*x,p.Y,end*z));
                    break;
                case "posts":
                    for (int j = -4; j <= 4; j++)
                    foreach (int d in new[] {-1,1})
                        Draw("post",p.Model,At(j*x/4,0,d*z));
                    break;
                case "waves":
                    for (int j = 0; j < 175; j++)
                    {
                        float wx = (j*131%296-148)*.1f, wz = (j*71%157-78)*.1f;
                        if (Math.Abs(wx) < 9.7f && Math.Abs(wz) < 5.2f) continue;
                        Draw("foam",p.Model,Matrix4x4.CreateScale(.45f+j%5*.27f,1,1)*
                            At(wx+.19f*MathF.Sin(j+time),p.Y,wz));
                    }
                    break;
                default:
                    float scale = 1/p.Footprint;
                    Draw(p.Role,p.Model,Matrix4x4.CreateScale(p.W*.01f*scale*(p.Mirror?-1:1),
                        p.Height,p.D*.01f*scale)*At(x,p.Y,z));
                    break;
            }
        }
    }

    static Matrix4x4 At(float x, float y, float z) => Matrix4x4.CreateTranslation(x,y,z);
}

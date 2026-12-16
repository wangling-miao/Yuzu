using System.Windows.Media.Media3D;

namespace Yuzu;

internal interface ICharacter
{
    Model3DGroup Model { get; }
    void Set(Rig pose, double seconds, bool idle);
}

internal sealed class Scene : Viewport3D
{
    readonly OrthographicCamera lens = new(new Point3D(0,0,12),new Vector3D(0,0,-1),new Vector3D(0,1,0),5);
    readonly ModelVisual3D actor = new();
    ICharacter? character;
    public Scene():this(false) { }
    internal Scene(bool squareSnapshot)
    {
        Camera=lens;
        ClipToBounds=true;
        IsHitTestVisible=false;
        var lights=new Model3DGroup();
        // Lit surfaces supply the previous ambient tint themselves. This
        // permits white ambient-only materials and lit parts in one mesh.
        lights.Children.Add(new AmbientLight(Colors.White));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(175,171,163),new(-.42,-.78,-1)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(85,89,122),new(.42,.3,-1)));
        lights.Freeze();
        Children.Add(new ModelVisual3D {Content=lights});
        Children.Add(actor);
        // An unattached square snapshot can be rendered inside a live WPF
        // selection event. Never depend on delivery of a later SizeChanged.
        if(squareSnapshot) lens.Width=4.55;
        else SizeChanged+=(_,_)=>lens.Width=Math.Max(4.55,3.86*ActualWidth/Math.Max(1,ActualHeight));
    }
    public void Replace(ICharacter item)
    {
        character=item;
        actor.Content=character.Model;
        Set(Rig.Neutral,0,true);
    }
    public void Set(Rig rig,double time,bool idle) => character?.Set(rig,time,idle);
}

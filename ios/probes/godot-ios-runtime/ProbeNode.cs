using Godot;
using MegaCrit.Sts2.Core.Nodes;

namespace Sts2Apple.GodotIosRuntime;

public partial class ProbeNode : Node
{
    public override void _Ready()
    {
        GD.Print($"[sts2-apple] Native AOT loaded: {typeof(NGame).Assembly.FullName}");
    }
}

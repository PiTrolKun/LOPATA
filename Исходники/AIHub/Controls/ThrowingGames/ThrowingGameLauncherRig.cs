using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Color = System.Windows.Media.Color;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameLauncherRig
{
    private static readonly MeshGeometry3D Sphere = (MeshGeometry3D)((GeometryModel3D)ThrowingGameCalibrationViewport.MannequinModel.Children[0]).Geometry;
    private static readonly Material Wood = Surface(154, 91, 48, 16);
    private static readonly Material DarkWood = Surface(111, 63, 35, 18);
    private static readonly Material Leather = Surface(100, 54, 31, 12);
    private static readonly Material Sole = Surface(51, 37, 31, 6);
    private static readonly Material Glove = Surface(172, 119, 72, 10);
    private static readonly Material Metal = Surface(138, 148, 153, 43);
    private static readonly Material Edge = Surface(187, 190, 185, 49);
    private static readonly Material Brass = Surface(210, 154, 73, 28);
    private static readonly Material Scarf = Surface(173, 47, 42, 13);
    private static readonly Material ScarfShadow = Surface(123, 32, 30, 8);
    private static readonly Material White = Surface(244, 233, 203, 24);
    private static readonly Material Dark = Surface(46, 34, 28, 12);
    private static readonly Material Iris = Surface(115, 64, 36, 24);
    private static readonly Model3DGroup Head = CreateHead();
    private static double Height => ThrowingGameLauncherAnimation.Height;

    private readonly Model3DGroup _body = new();
    private readonly ScaleTransform3D _bodyScale = new();
    private readonly Piece _hips;
    private readonly Piece _torso;
    private readonly Piece _neck;
    private readonly Piece _belt;
    private readonly Piece _buckle;
    private readonly Piece _scarf;
    private readonly Piece _scarfTail;
    private readonly Model3DGroup _head = new() { Children = { Head } };
    private readonly Arm _left;
    private readonly Arm _right;
    private readonly Leg _leftLeg;
    private readonly Leg _rightLeg;

    internal ThrowingGameLauncherRig()
    {
        _body.Transform = _bodyScale;
        _hips = new(_body, DarkWood);
        _torso = new(_body, Wood);
        _neck = new(_body, Metal);
        _belt = new(_body, Leather);
        _buckle = new(_body, Brass);
        _scarf = new(_body, Scarf);
        _scarfTail = new(_body, ScarfShadow);
        _left = new(_body);
        _right = new(_body);
        _leftLeg = new(_body);
        _rightLeg = new(_body);
        _body.Children.Add(_head);
    }

    internal Model3D Model => _body;

    internal void Update(ThrowingGameLauncherFrame pose, double modelScale)
    {
        var anchor = pose.Footing;
        _bodyScale.CenterX = anchor.X;
        _bodyScale.CenterY = anchor.Y;
        _bodyScale.CenterZ = anchor.Z;
        _bodyScale.ScaleX = _bodyScale.ScaleY = _bodyScale.ScaleZ = modelScale;
        if (modelScale != 1)
        {
            // Build the existing rig at its reference size, then scale it around its stance in the scene.
            pose = pose with
            {
                Pelvis = ReferencePoint(pose.Pelvis), Chest = ReferencePoint(pose.Chest), Head = ReferencePoint(pose.Head),
                LeftLeg = ReferenceLimb(pose.LeftLeg), RightLeg = ReferenceLimb(pose.RightLeg),
                LeftArm = ReferenceLimb(pose.LeftArm), RightArm = ReferenceLimb(pose.RightArm)
            };
        }
        var up = new Vector3D(0, 1, 0);
        var facing = pose.Facing;
        var right = pose.Right;
        var chestRight = pose.RightArm.Start - pose.LeftArm.Start;
        chestRight.Normalize();
        _hips.Place(pose.Pelvis, new(.128, .087, .069), facing);
        _torso.Link(pose.Pelvis, pose.Chest, .105, .070);
        _belt.Place(pose.Pelvis + up * (.035 * Height), new(.130, .037, .077), facing);
        _buckle.Place(pose.Pelvis + Height * (.046 * up + .071 * facing), new(.037, .025, .013), facing);
        _neck.Link(pose.Chest + up * (.014 * Height), pose.Head, .042, .039);
        _scarf.Place(pose.Chest + up * (.035 * Height), new(.077, .035, .068), facing);
        _scarfTail.Link(pose.Chest + Height * (.06 * chestRight + .042 * up), pose.Chest + Height * (.128 * chestRight - .044 * facing), .025, .014);
        _head.Transform = new MatrixTransform3D(Orient(pose.Head, new(1, 1, 1), Vector3D.CrossProduct(chestRight, up)));
        _left.Update(pose.LeftArm, facing, 0);
        _right.Update(pose.RightArm, facing, pose.GripOpening);
        _leftLeg.Update(pose.LeftLeg, facing);
        _rightLeg.Update(pose.RightLeg, facing);

        Point3D ReferencePoint(Point3D point) => anchor + (point - anchor) / modelScale;
        ThrowingGameLauncherLimb ReferenceLimb(ThrowingGameLauncherLimb limb) =>
            new(ReferencePoint(limb.Start), ReferencePoint(limb.Joint), ReferencePoint(limb.End));
    }

    private static Model3DGroup CreateHead()
    {
        var head = new Model3DGroup();
        var outline = new (double X, double Y)[]
        {
            (-.106,-.063), (-.12,-.033), (-.101,.035), (-.055,.087), (0,.114),
            (.055,.087), (.101,.035), (.12,-.033), (.106,-.063), (.035,-.068), (0,-.076), (-.035,-.068)
        };
        var metal = new MeshGeometry3D();
        var bevel = new MeshGeometry3D();
        for (var index = 0; index < outline.Length; index++)
        {
            var a = outline[index];
            var b = outline[(index + 1) % outline.Length];
            Triangle(metal, new(0, .013, .066), new(a.X * .92, a.Y * .93, .050), new(b.X * .92, b.Y * .93, .050));
            Triangle(metal, new(0, .013, -.05), new(b.X, b.Y, -.035), new(a.X, a.Y, -.035));
            Quad(bevel, new(a.X * .92, a.Y * .93, .050), new(a.X, a.Y, .020),
                new(b.X, b.Y, .020), new(b.X * .92, b.Y * .93, .050));
            Quad(metal, new(a.X, a.Y, .020), new(a.X, a.Y, -.035), new(b.X, b.Y, -.035), new(b.X, b.Y, .020));
        }
        metal.Freeze();
        bevel.Freeze();
        head.Children.Add(ThrowingGameProjectileModel.Surface(metal, Metal));
        head.Children.Add(ThrowingGameProjectileModel.Surface(bevel, Edge));
        foreach (var sign in new[] { -1d, 1d })
        {
            Eye(sign * .040, .015, .054, .024, .031, .012, Dark);
            Eye(sign * .040, .015, .061, .020, .025, .011, White);
            Eye(sign * .040 + .003, .013, .071, .010, .015, .006, Iris);
            Eye(sign * .040 + .004, .012, .075, .006, .011, .004, Dark);
            Eye(sign * .040 + .006, .020, .078, .0036, .0047, .002, White);
            Eye(sign * .042, .054, .053, .020, .0057, .007, Dark);
            Eye(sign * .082, -.043, .048, .006, .006, .004, Brass);
        }
        Eye(0, -.029, .062, .021, .0042, .005, Dark);
        Eye(0, -.053, .060, .006, .006, .004, Edge);
        head.Freeze();
        return head;

        void Eye(double x, double y, double z, double a, double b, double c, Material color)
        {
            var matrix = Matrix3D.Identity;
            matrix.Scale(new(a, b, c));
            matrix.Translate(new(x, y, z));
            head.Children.Add(new GeometryModel3D(Sphere, color) { Transform = new MatrixTransform3D(matrix) });
        }
    }

    private static void Triangle(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c)
    {
        var start = mesh.Positions.Count;
        mesh.Positions.Add(a);
        mesh.Positions.Add(b);
        mesh.Positions.Add(c);
        mesh.TriangleIndices.Add(start);
        mesh.TriangleIndices.Add(start + 1);
        mesh.TriangleIndices.Add(start + 2);
    }

    private static void Quad(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c, Point3D d)
    {
        Triangle(mesh, a, b, c);
        Triangle(mesh, a, c, d);
    }

    private static Matrix3D Orient(Point3D center, Vector3D radii, Vector3D forward)
    {
        var matrix = Matrix3D.Identity;
        matrix.Scale(radii * Height);
        matrix.Rotate(new Quaternion(new Vector3D(0, 1, 0), Math.Atan2(forward.X, forward.Z) * 180 / Math.PI));
        matrix.Translate((Vector3D)center);
        return matrix;
    }

    internal static Material Surface(byte r, byte g, byte b, double shine)
    {
        var diffuse = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(r, g, b)));
        var gloss = new SpecularMaterial(new SolidColorBrush(Color.FromArgb(70, 234, 239, 248)), shine);
        var material = new MaterialGroup { Children = { diffuse, gloss } };
        material.Freeze();
        return material;
    }

    internal static GeometryModel3D Rod(Point3D a, Point3D b, double radius, Material material)
    {
        var result = new GeometryModel3D(Sphere, material);
        result.Transform = new MatrixTransform3D(LinkTransform(a, b, radius, radius));
        return result;
    }

    private static Matrix3D LinkTransform(Point3D a, Point3D b, double width, double depth)
    {
        var axis = b - a;
        var matrix = Matrix3D.Identity;
        matrix.Scale(new(width, Math.Max(.0001, axis.Length * .57), depth));
        if (axis.LengthSquared > 1e-10) matrix.Rotate(ThrowingGameCalibrationProjection.AlignUp(axis));
        matrix.Translate((Vector3D)(a + axis * .5));
        return matrix;
    }

    private sealed class Piece
    {
        private readonly MatrixTransform3D _transform = new();
        internal Piece(Model3DGroup root, Material material) =>
            root.Children.Add(new GeometryModel3D(Sphere, material) { Transform = _transform });
        internal void Place(Point3D center, Vector3D radii, Vector3D direction) => _transform.Matrix = Orient(center, radii, direction);
        internal void Link(Point3D a, Point3D b, double width, double depth) =>
            _transform.Matrix = LinkTransform(a, b, width * Height, depth * Height);
    }

    private sealed class Arm(Model3DGroup root)
    {
        private readonly Piece _upper = new(root, Wood);
        private readonly Piece _lower = new(root, DarkWood);
        private readonly Piece _joint = new(root, Metal);
        private readonly Piece _hand = new(root, Glove);
        private readonly Piece[] _fingers = [new(root, Glove), new(root, Glove), new(root, Glove)];

        internal void Update(ThrowingGameLauncherLimb pose, Vector3D direction, double open)
        {
            _upper.Link(pose.Start, pose.Joint, .035, .034);
            _lower.Link(pose.Joint, pose.End, .038, .034);
            _joint.Place(pose.Joint, new(.038, .037, .038), direction);
            _hand.Place(pose.End, new(.038, .044, .052), direction);
            var right = Vector3D.CrossProduct(new(0, 1, 0), direction);
            for (var index = 0; index < _fingers.Length; index++)
            {
                var width = (index - 1) * .022;
                var palm = pose.End + Height * (width * right + .034 * direction);
                var beyond = palm + Height * ((.008 + .029 * open) * direction - (1 - open) * new Vector3D(0, .031, 0)
                    + open * .28 * width * right);
                _fingers[index].Link(palm, beyond, .012, .013);
            }
        }
    }

    private sealed class Leg(Model3DGroup root)
    {
        private readonly Piece _upper = new(root, Wood);
        private readonly Piece _lower = new(root, DarkWood);
        private readonly Piece _knee = new(root, Metal);
        private readonly Piece _boot = new(root, Leather);
        private readonly Piece _heel = new(root, Leather);
        private readonly Piece _sole = new(root, Sole);
        private readonly Piece _laces = new(root, Brass);

        internal void Update(ThrowingGameLauncherLimb pose, Vector3D direction)
        {
            var up = new Vector3D(0, 1, 0);
            _upper.Link(pose.Start, pose.Joint, .048, .040);
            _lower.Link(pose.Joint, pose.End, .040, .039);
            _knee.Place(pose.Joint, new(.047, .044, .042), direction);
            _heel.Place(pose.End + Height * .014 * up, new(.047, .066, .048), direction);
            _boot.Place(pose.End + Height * (.045 * direction - .005 * up), new(.052, .043, .090), direction);
            _sole.Place(pose.End + Height * (.049 * direction - .032 * up), new(.053, .018, .095), direction);
            _laces.Place(pose.End + Height * (.050 * direction + .035 * up), new(.033, .010, .024), direction);
        }
    }
}

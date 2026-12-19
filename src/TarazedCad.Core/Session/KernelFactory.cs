using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Mesh;
using TarazedCad.Step;

namespace TarazedCad.Core.Session;

/// <summary>
/// Auto (the default) and TarazedOnly: TarazedCad's own exact kernel, the Tarazed kernel. Mesh: the built-in mesh
/// kernel, where every body is made of flat triangles.
/// </summary>
public enum KernelChoice
{
    Auto, Mesh,
    /// <summary>The Tarazed kernel asked for by name: the same as Auto.</summary>
    TarazedOnly,
}

/// <summary>Creates the geometry kernel: the Tarazed kernel, or the mesh kernel when that is asked for.</summary>
public static class KernelFactory
{
    public static IGeometryKernel Create(KernelChoice choice, out string description)
    {
        if (choice == KernelChoice.Mesh)
        {
            description = "Mesh kernel";
            return CreateMeshKernel();
        }
        description = "Tarazed exact B-rep kernel";
        return new TarazedCad.Kernel.Brep.BrepKernel();
    }

    /// <summary>The pure C# kernel with the pure C# STEP reader/writer plugged in.</summary>
    public static MeshKernel CreateMeshKernel()
    {
        // The STEP writer callback needs the kernel itself (to tessellate each body), but the kernel is being
        // constructed: the lambda captures the variable, which is assigned before any export can run.
        MeshKernel? kernel = null;
        kernel = new MeshKernel(
            (path, tess) => StepReader.Read(path, tess),
            (path, items) => StepWriter.Write(path, items.Select(i => new StepWriteBody(i.Name, MeshOf(kernel!, i), i.Color, i.Transform)).ToList()));
        return kernel;
    }

    /// <summary>The body's faceted shape with the export's face colours on its faces.</summary>
    private static ShapeMesh MeshOf(MeshKernel kernel, ExportItem item)
    {
        // Tessellation: turning the body's surfaces into triangles. The mesh kernel's STEP export writes faceted
        // (triangle) faces, so the Fine setting decides how closely curved faces are approximated in the file.
        var mesh = kernel.Tessellate(item.Shape, TessellationOptions.Fine);
        if (item.FaceColors != null)
            foreach (var (face, color) in item.FaceColors)
                if (face >= 0 && face < mesh.Faces.Count) mesh.Faces[face].Color = color;
        return mesh;
    }
}

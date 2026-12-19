// Ported from Draco (https://github.com/google/draco): compression/attributes/prediction_schemes/*_decoder.h,
// *_decoding_transform.h, *_transform_base.h, *_predictor*.h, compression/attributes/normal_compression_utils.h,
// core/math_utils.h, core/vector_d.h. Copyright 2016 The Draco Authors. Licensed under the Apache License,
// Version 2.0 (see docs/notices/draco.txt). C# port and modifications for TarazedCad.

namespace TarazedCad.Compression.Draco;

// Prediction: each attribute value is coded as a correction to a prediction made from values decoded earlier (the
// previous value, or neighbours on the mesh). The prediction transform defines how prediction and correction combine
// back into the value, and the decoder must reproduce the encoder's predictions bit for bit.
// Integer arithmetic below deliberately wraps like the reference (which casts through unsigned types).

internal static class PredictionMethod
{
    public const int None = -2, Undefined = -1, Difference = 0, Parallelogram = 1, MultiParallelogram = 2,
        TexCoordsDeprecated = 3, ConstrainedMultiParallelogram = 4, TexCoordsPortable = 5, GeometricNormal = 6, Count = 7;
}

internal static class PredictionTransformType
{
    public const int None = -1, Delta = 0, Wrap = 1, NormalOctahedron = 2, NormalOctahedronCanonicalized = 3, Count = 4;
}

// Octahedral coordinates: a unit vector scaled so |x| + |y| + |z| = 1 lies on an octahedron; unfolding the octahedron
// onto a square gives two coordinates (s, t), here integers 0..MaxValue with the +x hemisphere in the central diamond
// |s - c| + |t - c| <= c and the -x hemisphere folded into the four corner triangles.
/// <summary>Draco's OctahedronToolBox (octahedral normal coordinates).</summary>
internal sealed class OctahedronToolBox
{
    public int QuantizationBits = -1, MaxQuantizedValue = -1, MaxValue = -1, CenterValue = -1;
    private float _dequantizationScale = 1f;

    public bool IsInitialized => QuantizationBits != -1;

    public bool SetQuantizationBits(int q)
    {
        if (q < 2 || q > 30) return false;
        QuantizationBits = q;
        MaxQuantizedValue = (int)((1u << q) - 1);
        MaxValue = MaxQuantizedValue - 1;
        _dequantizationScale = 2f / MaxValue;
        CenterValue = MaxValue / 2;
        return true;
    }

    // Points on the square's border represent the same direction twice (the fold edges); map them to one choice.
    private void CanonicalizeOctahedralCoords(int s, int t, out int outS, out int outT)
    {
        if ((s == 0 && t == 0) || (s == 0 && t == MaxValue) || (s == MaxValue && t == 0)) { s = MaxValue; t = MaxValue; }
        else if (s == 0 && t > CenterValue) t = CenterValue - (t - CenterValue);
        else if (s == MaxValue && t < CenterValue) t = CenterValue + (CenterValue - t);
        else if (t == MaxValue && s < CenterValue) s = CenterValue + (CenterValue - s);
        else if (t == 0 && s > CenterValue) s = CenterValue - (s - CenterValue);
        outS = s; outT = t;
    }

    private static int Abs(int x) => unchecked(x < 0 ? -x : x);
    private static long Abs(long x) => unchecked(x < 0 ? -x : x);

    public void IntegerVectorToQuantizedOctahedralCoords(int v0, int v1, int v2, out int outS, out int outT)
    {
        unchecked
        {
            int s, t;
            if (v0 >= 0)
            {
                s = v1 + CenterValue;
                t = v2 + CenterValue;
            }
            else
            {
                s = v1 < 0 ? Abs(v2) : MaxValue - Abs(v2);
                t = v2 < 0 ? Abs(v1) : MaxValue - Abs(v1);
            }
            CanonicalizeOctahedralCoords(s, t, out outS, out outT);
        }
    }

    // Scales an integer vector so its 1-norm is CenterValue, the radius of the octahedron in integer units.
    public void CanonicalizeIntegerVector(ref int v0, ref int v1, ref int v2)
    {
        unchecked
        {
            long absSum = (long)Abs(v0) + Abs(v1) + Abs(v2);
            if (absSum == 0) { v0 = CenterValue; return; }
            v0 = (int)((long)v0 * CenterValue / absSum);
            v1 = (int)((long)v1 * CenterValue / absSum);
            v2 = v2 >= 0 ? CenterValue - Abs(v0) - Abs(v1) : -(CenterValue - Abs(v0) - Abs(v1));
        }
    }

    public void QuantizedOctahedralCoordsToUnitVector(int inS, int inT, Span<float> outVector)
    {
        float y = inS * _dequantizationScale - 1f;
        float z = inT * _dequantizationScale - 1f;
        float x = 1f - MathF.Abs(y) - MathF.Abs(z);
        float xOffset = -x;
        xOffset = xOffset < 0 ? 0 : xOffset;
        y += y < 0 ? xOffset : -xOffset;
        z += z < 0 ? xOffset : -xOffset;
        float normSquared = x * x + y * y + z * z;
        if (normSquared < 1e-6)
        {
            outVector[0] = 0; outVector[1] = 0; outVector[2] = 0;
        }
        else
        {
            float d = 1f / MathF.Sqrt(normSquared);
            outVector[0] = x * d; outVector[1] = y * d; outVector[2] = z * d;
        }
    }

    public bool IsInDiamond(int s, int t) => unchecked((uint)Abs(s) + (uint)Abs(t)) <= (uint)CenterValue;

    // Reflects a point (relative to the centre) between the inner diamond and the outer triangles, i.e. between the
    // two hemispheres, by mirroring it in the diamond's edge in its quadrant.
    public void InvertDiamond(ref int s, ref int t)
    {
        unchecked
        {
            int signS, signT;
            if (s >= 0 && t >= 0) { signS = 1; signT = 1; }
            else if (s <= 0 && t <= 0) { signS = -1; signT = -1; }
            else { signS = s > 0 ? 1 : -1; signT = t > 0 ? 1 : -1; }
            uint cornerS = (uint)(signS * CenterValue);
            uint cornerT = (uint)(signT * CenterValue);
            uint us = (uint)s, ut = (uint)t;
            us = us + us - cornerS;
            ut = ut + ut - cornerT;
            if (signS * signT >= 0) { uint temp = us; us = (uint)-(int)ut; ut = (uint)-(int)temp; }
            else (us, ut) = (ut, us);
            us += cornerS;
            ut += cornerT;
            s = (int)us / 2;
            t = (int)ut / 2;
        }
    }

    // Wraps a coordinate offset into -CenterValue..CenterValue (modulo MaxQuantizedValue).
    public int ModMax(int x)
    {
        unchecked
        {
            if (x > CenterValue) return x - MaxQuantizedValue;
            if (x < -CenterValue) return x + MaxQuantizedValue;
            return x;
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Transforms

internal abstract class PredictionTransform
{
    public abstract int Type { get; }
    public virtual void Init(int numComponents) { }
    public abstract void DecodeTransformData(DracoBuffer buffer);
    public virtual bool AreCorrectionsPositive => false;
    public virtual int QuantizationBits => -1;
    /// <summary>dst[dstOff..] = original value from the prediction pred[predOff..] and correction corr[corrOff..].</summary>
    public abstract void ComputeOriginalValue(int[] pred, int predOff, int[] corr, int corrOff, int[] dst, int dstOff);
}

// Wrap transform: the prediction is clamped to the attribute's [min, max] and the sum wraps around within that range,
// so the encoder can always choose a correction no larger than about half the range.
/// <summary>PredictionSchemeWrapDecodingTransform&lt;int32&gt;.</summary>
internal sealed class WrapTransform : PredictionTransform
{
    private int _numComponents, _minValue, _maxValue, _maxDif;
    private int[] _clamped = Array.Empty<int>();

    public override int Type => PredictionTransformType.Wrap;

    public override void Init(int numComponents)
    {
        _numComponents = numComponents;
        _clamped = new int[numComponents];
    }

    public override void DecodeTransformData(DracoBuffer buffer)
    {
        int min = buffer.ReadInt32("wrap transform minimum");
        int max = buffer.ReadInt32("wrap transform maximum");
        if (min > max) throw DracoBuffer.Corrupt("wrap transform minimum above maximum");
        _minValue = min; _maxValue = max;
        long dif = (long)max - min;
        if (dif < 0 || dif >= int.MaxValue) throw DracoBuffer.Corrupt("wrap transform range too large");
        _maxDif = 1 + (int)dif;
    }

    public override void ComputeOriginalValue(int[] pred, int predOff, int[] corr, int corrOff, int[] dst, int dstOff)
    {
        var clamped = _clamped;
        for (int i = 0; i < _numComponents; i++)
        {
            int p = pred[predOff + i];
            clamped[i] = p > _maxValue ? _maxValue : p < _minValue ? _minValue : p;
        }
        for (int i = 0; i < _numComponents; i++)
        {
            long value = (long)clamped[i] + corr[corrOff + i];
            if (value > _maxValue) value -= _maxDif;
            else if (value < _minValue) value += _maxDif;
            dst[dstOff + i] = unchecked((int)value);
        }
    }
}

// Corrections are added in the hemisphere of the prediction: a prediction in the outer triangles is first reflected
// into the diamond, the correction added with wrap-around, and the result reflected back, so a small correction
// always means a nearby direction. The canonicalized variant also rotates the prediction into the bottom-left
// quadrant before adding the correction and rotates the result back afterwards.
/// <summary>Normal octahedron decoding transforms (plain and canonicalized).</summary>
internal sealed class OctahedronTransform : PredictionTransform
{
    private readonly bool _canonicalized;
    private readonly OctahedronToolBox _box = new();

    public OctahedronTransform(bool canonicalized) => _canonicalized = canonicalized;

    public override int Type => _canonicalized ? PredictionTransformType.NormalOctahedronCanonicalized : PredictionTransformType.NormalOctahedron;
    public override bool AreCorrectionsPositive => true;
    public override int QuantizationBits => _box.QuantizationBits;

    private bool SetMaxQuantizedValue(int maxQuantizedValue)
    {
        if (maxQuantizedValue % 2 == 0) return false;
        int q = 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)maxQuantizedValue);
        return _box.SetQuantizationBits(q);
    }

    public override void DecodeTransformData(DracoBuffer buffer)
    {
        // Transform data: the maximum quantized value (2^bits - 1, hence odd), then, for the canonicalized transform
        // and pre-2.2 streams, a centre value that is read and ignored.
        int maxQuantizedValue = buffer.ReadInt32("octahedron transform maximum");
        if (_canonicalized || buffer.Version < DracoBuffer.V(2, 2)) buffer.ReadInt32("octahedron transform center");
        if (!SetMaxQuantizedValue(maxQuantizedValue)) throw DracoBuffer.Corrupt($"bad octahedron quantization maximum {maxQuantizedValue}");
    }

    public override void ComputeOriginalValue(int[] pred, int predOff, int[] corr, int corrOff, int[] dst, int dstOff)
    {
        unchecked
        {
            int c = _box.CenterValue;
            int p0 = pred[predOff], p1 = pred[predOff + 1];
            int c0 = corr[corrOff], c1 = corr[corrOff + 1];
            int o0, o1;
            if (!_canonicalized)
            {
                p0 = (int)((uint)p0 - (uint)c);
                p1 = (int)((uint)p1 - (uint)c);
                bool inDiamond = _box.IsInDiamond(p0, p1);
                if (!inDiamond) _box.InvertDiamond(ref p0, ref p1);
                o0 = _box.ModMax((int)((uint)p0 + (uint)c0));
                o1 = _box.ModMax((int)((uint)p1 + (uint)c1));
                if (!inDiamond) _box.InvertDiamond(ref o0, ref o1);
                o0 = (int)((uint)o0 + (uint)c);
                o1 = (int)((uint)o1 + (uint)c);
            }
            else
            {
                p0 -= c; p1 -= c;
                bool inDiamond = _box.IsInDiamond(p0, p1);
                if (!inDiamond) _box.InvertDiamond(ref p0, ref p1);
                bool inBottomLeft = IsInBottomLeft(p0, p1);
                int rotation = GetRotationCount(p0, p1);
                if (!inBottomLeft) RotatePoint(ref p0, ref p1, rotation);
                o0 = _box.ModMax((int)((uint)p0 + (uint)c0));
                o1 = _box.ModMax((int)((uint)p1 + (uint)c1));
                if (!inBottomLeft) RotatePoint(ref o0, ref o1, (4 - rotation) % 4);
                if (!inDiamond) _box.InvertDiamond(ref o0, ref o1);
                o0 += c; o1 += c;
            }
            dst[dstOff] = o0;
            dst[dstOff + 1] = o1;
        }
    }

    private static int GetRotationCount(int x, int y)
    {
        if (x == 0) return y == 0 ? 0 : y > 0 ? 3 : 1;
        if (x > 0) return y >= 0 ? 2 : 1;
        return y <= 0 ? 0 : 3;
    }

    private static void RotatePoint(ref int x, ref int y, int rotation)
    {
        unchecked
        {
            int a = x, b = y;
            switch (rotation)
            {
                case 1: x = b; y = -a; break;
                case 2: x = -a; y = -b; break;
                case 3: x = -b; y = a; break;
            }
        }
    }

    private static bool IsInBottomLeft(int x, int y) => (x == 0 && y == 0) || (x < 0 && y <= 0);
}

// ---------------------------------------------------------------------------------------------------------------
// Prediction schemes

/// <summary>Connectivity a mesh prediction scheme works on (Draco's MeshPredictionSchemeData).</summary>
internal sealed class MeshPredictionData
{
    public required CornerTable Table;
    public required int[] DataToCorner;
    public required int[] VertexToData;
}

internal abstract class PredictionScheme
{
    protected readonly PredictionTransform Transform;
    protected PredictionScheme(PredictionTransform transform) => Transform = transform;

    public virtual int NumParentAttributes => 0;
    /// <summary>Called with the portable position attribute for schemes that need it.</summary>
    public virtual void SetParentAttribute(PointAttr att) { }
    public bool AreCorrectionsPositive => Transform.AreCorrectionsPositive;
    public string TransformName => Transform.GetType().Name + (Transform.Type == PredictionTransformType.NormalOctahedronCanonicalized ? "Canonicalized" : "");
    public virtual void SetMaxNumPredictedValues(int num) { }
    public virtual void DecodePredictionData(DracoBuffer buffer) => Transform.DecodeTransformData(buffer);
    /// <summary>Converts corrections to values in place; <paramref name="entryToPoint"/> maps value entries to points.</summary>
    public abstract void ComputeOriginalValues(int[] data, int size, int numComponents, int[] entryToPoint);

    protected static InvalidDataException Corrupt(string what) => DracoBuffer.Corrupt("prediction: " + what);
}

// Difference prediction: each value is predicted by the previous value in the sequence (the first by zero).
internal sealed class DeltaPrediction : PredictionScheme
{
    public DeltaPrediction(PredictionTransform t) : base(t) { }

    public override void ComputeOriginalValues(int[] data, int size, int numComponents, int[] entryToPoint)
    {
        Transform.Init(numComponents);
        var zero = new int[numComponents];
        Transform.ComputeOriginalValue(zero, 0, data, 0, data, 0);
        for (int i = numComponents; i < size; i += numComponents)
            Transform.ComputeOriginalValue(data, i - numComponents, data, i, data, i);
    }
}

internal abstract class MeshPrediction : PredictionScheme
{
    protected readonly MeshPredictionData Mesh;
    protected MeshPrediction(PredictionTransform t, MeshPredictionData mesh) : base(t) => Mesh = mesh;

    // Parallelogram rule: the triangle across the edge opposite corner ci has vertices next, prev and opp. If all
    // three were decoded already, predict ci's value as next + prev - opp, completing the parallelogram over that
    // edge.
    /// <summary>ComputeParallelogramPrediction.</summary>
    protected static bool ParallelogramPrediction(int dataEntryId, int ci, CornerTable table, int[] vertexToData, int[] data,
        int numComponents, int[] outPrediction, int outOffset)
    {
        int oci = table.Opposite(ci);
        if (oci < 0) return false;
        int vertOpp = vertexToData[table.Vertex(oci)];
        int vertNext = vertexToData[table.Vertex(CornerTable.Next(oci))];
        int vertPrev = vertexToData[table.Vertex(CornerTable.Previous(oci))];
        if (vertOpp < dataEntryId && vertNext < dataEntryId && vertPrev < dataEntryId)
        {
            int oppOff = vertOpp * numComponents, nextOff = vertNext * numComponents, prevOff = vertPrev * numComponents;
            for (int c = 0; c < numComponents; c++)
                outPrediction[outOffset + c] = unchecked((int)((long)data[nextOff + c] + data[prevOff + c] - data[oppOff + c]));
            return true;
        }
        return false;
    }

    protected void CheckSize(int size, int numComponents)
    {
        if ((long)Mesh.DataToCorner.Length * numComponents > size) throw Corrupt("more encoded values than attribute entries");
    }
}

internal sealed class ParallelogramPrediction : MeshPrediction
{
    public ParallelogramPrediction(PredictionTransform t, MeshPredictionData mesh) : base(t, mesh) { }

    public override void ComputeOriginalValues(int[] data, int size, int numComponents, int[] entryToPoint)
    {
        Transform.Init(numComponents);
        var table = Mesh.Table;
        var v2d = Mesh.VertexToData;
        var pred = new int[numComponents];
        Transform.ComputeOriginalValue(pred, 0, data, 0, data, 0);
        CheckSize(size, numComponents);
        var d2c = Mesh.DataToCorner;
        for (int p = 1; p < d2c.Length; p++)
        {
            int dst = p * numComponents;
            if (!ParallelogramPrediction(p, d2c[p], table, v2d, data, numComponents, pred, 0))
                Transform.ComputeOriginalValue(data, (p - 1) * numComponents, data, dst, data, dst);
            else
                Transform.ComputeOriginalValue(pred, 0, data, dst, data, dst);
        }
    }
}

/// <summary>Deprecated multi-parallelogram prediction (decoded for old streams).</summary>
internal sealed class MultiParallelogramPrediction : MeshPrediction
{
    public MultiParallelogramPrediction(PredictionTransform t, MeshPredictionData mesh) : base(t, mesh) { }

    public override void ComputeOriginalValues(int[] data, int size, int numComponents, int[] entryToPoint)
    {
        Transform.Init(numComponents);
        var pred = new int[numComponents];
        var para = new int[numComponents];
        Transform.ComputeOriginalValue(pred, 0, data, 0, data, 0);
        var table = Mesh.Table;
        var v2d = Mesh.VertexToData;
        CheckSize(size, numComponents);
        var d2c = Mesh.DataToCorner;
        int guardMax = table.NumCorners + 1;
        for (int p = 1; p < d2c.Length; p++)
        {
            // Average the parallelogram predictions of every face around the vertex; delta prediction if there are
            // none.
            int start = d2c[p];
            int corner = start;
            int num = 0;
            Array.Clear(pred);
            int guard = guardMax;
            while (corner >= 0)
            {
                if (ParallelogramPrediction(p, corner, table, v2d, data, numComponents, para, 0))
                {
                    for (int c = 0; c < numComponents; c++) pred[c] = unchecked(pred[c] + para[c]);
                    num++;
                }
                corner = table.SwingRight(corner);
                if (corner == start || --guard < 0) corner = -1;
            }
            int dst = p * numComponents;
            if (num == 0) Transform.ComputeOriginalValue(data, (p - 1) * numComponents, data, dst, data, dst);
            else
            {
                for (int c = 0; c < numComponents; c++) pred[c] /= num;
                Transform.ComputeOriginalValue(pred, 0, data, dst, data, dst);
            }
        }
    }
}

internal sealed class ConstrainedMultiParallelogramPrediction : MeshPrediction
{
    private const int MaxNumParallelograms = 4;
    private readonly bool[][] _isCreaseEdge = new bool[MaxNumParallelograms][];

    public ConstrainedMultiParallelogramPrediction(PredictionTransform t, MeshPredictionData mesh) : base(t, mesh)
    {
        for (int i = 0; i < MaxNumParallelograms; i++) _isCreaseEdge[i] = Array.Empty<bool>();
    }

    // Crease flags come in four lists, one per number of parallelograms available (1-4). A set flag marks a
    // parallelogram that crosses a crease and must be left out of the average.
    public override void DecodePredictionData(DracoBuffer buffer)
    {
        if (buffer.Version < DracoBuffer.V(2, 2))
        {
            byte mode = buffer.ReadByte("multi-parallelogram mode");
            if (mode != 0) throw Corrupt($"unknown multi-parallelogram mode {mode}");
        }
        for (int i = 0; i < MaxNumParallelograms; i++)
        {
            uint numFlags = buffer.ReadVarUInt32("crease edge count");
            if (numFlags > (uint)Mesh.Table.NumCorners) throw Corrupt("more crease flags than corners");
            if (numFlags > 0)
            {
                var flags = new bool[numFlags];
                var dec = new RAnsBitDecoder();
                dec.StartDecoding(buffer);
                for (int j = 0; j < flags.Length; j++) flags[j] = dec.DecodeNextBit();
                _isCreaseEdge[i] = flags;
            }
        }
        base.DecodePredictionData(buffer);
    }

    public override void ComputeOriginalValues(int[] data, int size, int numComponents, int[] entryToPoint)
    {
        Transform.Init(numComponents);
        var predVals = new int[MaxNumParallelograms * numComponents];
        Transform.ComputeOriginalValue(predVals, 0, data, 0, data, 0);
        var table = Mesh.Table;
        var v2d = Mesh.VertexToData;
        var creasePos = new int[MaxNumParallelograms];
        var multi = new int[numComponents];
        CheckSize(size, numComponents);
        var d2c = Mesh.DataToCorner;
        int guardMax = 2 * table.NumCorners + 2;
        for (int p = 1; p < d2c.Length; p++)
        {
            int start = d2c[p];
            int corner = start;
            int num = 0;
            bool firstPass = true;
            int guard = guardMax;
            while (corner >= 0)
            {
                if (ParallelogramPrediction(p, corner, table, v2d, data, numComponents, predVals, num * numComponents))
                {
                    num++;
                    if (num == MaxNumParallelograms) break;
                }
                corner = firstPass ? table.SwingLeft(corner) : table.SwingRight(corner);
                if (corner == start) break;
                if (corner < 0 && firstPass)
                {
                    firstPass = false;
                    corner = table.SwingRight(start);
                }
                if (--guard < 0) break;
            }
            int numUsed = 0;
            if (num > 0)
            {
                Array.Clear(multi);
                for (int i = 0; i < num; i++)
                {
                    int context = num - 1;
                    int pos = creasePos[context]++;
                    var flags = _isCreaseEdge[context];
                    if (flags.Length <= pos) throw Corrupt("missing crease flags");
                    if (!flags[pos])
                    {
                        numUsed++;
                        for (int j = 0; j < numComponents; j++) multi[j] = unchecked(multi[j] + predVals[i * numComponents + j]);
                    }
                }
            }
            int dst = p * numComponents;
            if (numUsed == 0) Transform.ComputeOriginalValue(data, (p - 1) * numComponents, data, dst, data, dst);
            else
            {
                for (int c = 0; c < numComponents; c++) multi[c] /= numUsed;
                Transform.ComputeOriginalValue(multi, 0, data, dst, data, dst);
            }
        }
    }
}

/// <summary>MeshPredictionSchemeTexCoordsPortableDecoder / ...Predictor (integer UV prediction from positions).</summary>
internal sealed class TexCoordsPortablePrediction : MeshPrediction
{
    private PointAttr? _pos;
    private int[] _entryToPoint = Array.Empty<int>();
    private bool[] _orientations = Array.Empty<bool>();
    private int _numOrientations;
    private int _maxNumPredictedValues = -1;
    private readonly int[] _predicted = new int[2];

    public TexCoordsPortablePrediction(PredictionTransform t, MeshPredictionData mesh) : base(t, mesh) { }

    public override int NumParentAttributes => 1;

    public override void SetParentAttribute(PointAttr att)
    {
        if (att.Type != 0) throw Corrupt("texture coordinate prediction needs a position attribute");
        if (att.Components != 3) throw Corrupt("texture coordinate prediction needs 3-component positions");
        _pos = att;
    }

    public override void SetMaxNumPredictedValues(int num) => _maxNumPredictedValues = num;

    public override void DecodePredictionData(DracoBuffer buffer)
    {
        int numOrientations = buffer.ReadInt32("texture coordinate orientation count");
        if (numOrientations < 0) throw Corrupt("negative orientation count");
        if (_maxNumPredictedValues != -1 && numOrientations > _maxNumPredictedValues) throw Corrupt("too many orientations");
        _orientations = new bool[numOrientations];
        _numOrientations = numOrientations;
        bool last = true;
        var dec = new RAnsBitDecoder();
        dec.StartDecoding(buffer);
        for (int i = 0; i < numOrientations; i++)
        {
            if (!dec.DecodeNextBit()) last = !last;
            _orientations[i] = last;
        }
        base.DecodePredictionData(buffer);
    }

    public override void ComputeOriginalValues(int[] data, int size, int numComponents, int[] entryToPoint)
    {
        if (numComponents != 2) throw Corrupt("texture coordinate prediction needs 2 components");
        if (_pos?.Portable == null) throw Corrupt("texture coordinate prediction without positions");
        _entryToPoint = entryToPoint;
        Transform.Init(numComponents);
        CheckSize(size, numComponents);
        var d2c = Mesh.DataToCorner;
        for (int p = 0; p < d2c.Length; p++)
        {
            ComputePredictedValue(d2c[p], data, p);
            int dst = p * 2;
            Transform.ComputeOriginalValue(_predicted, 0, data, dst, data, dst);
        }
    }

    private void GetPosition(int entryId, out long x, out long y, out long z)
    {
        int point = _entryToPoint[entryId];
        var pos = _pos!;
        int v = pos.Map == null ? point : pos.Map[point];
        var d = pos.Portable!;
        x = d[v * 3]; y = d[v * 3 + 1]; z = d[v * 3 + 2];
    }

    private static long Abs(long v) => unchecked(v < 0 ? -v : v);

    // UV prediction from positions: project the new vertex's 3D position onto the edge from next to prev, take the
    // same fraction along the UV edge, then step perpendicular to it by the matching distance. The orientation bit
    // says which side of the edge. All in 64-bit integers so the result matches the encoder exactly.
    private void ComputePredictedValue(int cornerId, int[] data, int dataId)
    {
        unchecked
        {
            var table = Mesh.Table;
            int nextCorner = CornerTable.Next(cornerId), prevCorner = CornerTable.Previous(cornerId);
            int nextDataId = Mesh.VertexToData[table.Vertex(nextCorner)];
            int prevDataId = Mesh.VertexToData[table.Vertex(prevCorner)];
            if (prevDataId < dataId && nextDataId < dataId)
            {
                long nU = data[nextDataId * 2], nV = data[nextDataId * 2 + 1];
                long pU = data[prevDataId * 2], pV = data[prevDataId * 2 + 1];
                if (pU == nU && pV == nV)
                {
                    _predicted[0] = (int)pU; _predicted[1] = (int)pV;
                    return;
                }
                GetPosition(dataId, out long tx, out long ty, out long tz);
                GetPosition(nextDataId, out long nx, out long ny, out long nz);
                GetPosition(prevDataId, out long px, out long py, out long pz);
                long pnX = px - nx, pnY = py - ny, pnZ = pz - nz;
                ulong pnNorm2 = (ulong)(pnX * pnX + pnY * pnY + pnZ * pnZ);
                if (pnNorm2 != 0)
                {
                    long cnX = tx - nx, cnY = ty - ny, cnZ = tz - nz;
                    long cnDotPn = pnX * cnX + pnY * cnY + pnZ * cnZ;
                    long pnU = pU - nU, pnV = pV - nV;
                    long nUvAbsMax = Math.Max(Abs(nU), Abs(nV));
                    if ((ulong)nUvAbsMax > (ulong)long.MaxValue / pnNorm2) throw Corrupt("texture coordinate prediction overflow");
                    long pnUvAbsMax = Math.Max(Abs(pnU), Abs(pnV));
                    if (Abs(cnDotPn) > long.MaxValue / pnUvAbsMax) throw Corrupt("texture coordinate prediction overflow");
                    long xU = (long)((ulong)nU * pnNorm2 + (ulong)pnU * (ulong)cnDotPn);
                    long xV = (long)((ulong)nV * pnNorm2 + (ulong)pnV * (ulong)cnDotPn);
                    long pnAbsMax = Math.Max(Math.Max(Abs(pnX), Abs(pnY)), Abs(pnZ));
                    if (Abs(cnDotPn) > long.MaxValue / pnAbsMax) throw Corrupt("texture coordinate prediction overflow");
                    long norm2Signed = (long)pnNorm2;
                    long xPosX = nx + cnDotPn * pnX / norm2Signed;
                    long xPosY = ny + cnDotPn * pnY / norm2Signed;
                    long xPosZ = nz + cnDotPn * pnZ / norm2Signed;
                    long dx = tx - xPosX, dy = ty - xPosY, dz = tz - xPosZ;
                    ulong cxNorm2 = (ulong)(dx * dx + dy * dy + dz * dz);
                    long cxU = pnV, cxV = -pnU;
                    long normSquared = (long)IntSqrt(cxNorm2 * pnNorm2);
                    cxU *= normSquared;
                    cxV *= normSquared;
                    if (_numOrientations == 0) throw Corrupt("ran out of texture coordinate orientations");
                    bool orientation = _orientations[--_numOrientations];
                    long predU, predV;
                    if (orientation)
                    {
                        predU = (long)((ulong)xU + (ulong)cxU) / norm2Signed;
                        predV = (long)((ulong)xV + (ulong)cxV) / norm2Signed;
                    }
                    else
                    {
                        predU = (long)((ulong)xU - (ulong)cxU) / norm2Signed;
                        predV = (long)((ulong)xV - (ulong)cxV) / norm2Signed;
                    }
                    _predicted[0] = (int)predU;
                    _predicted[1] = (int)predV;
                    return;
                }
            }
            // Fallback to a neighbour's value. As in the reference, the else branch overrides the previous-corner
            // choice (with the last decoded value) when only the previous corner is decoded.
            int dataOffset = 0;
            if (prevDataId < dataId) dataOffset = prevDataId * 2;
            if (nextDataId < dataId) dataOffset = nextDataId * 2;
            else
            {
                if (dataId > 0) dataOffset = (dataId - 1) * 2;
                else { _predicted[0] = 0; _predicted[1] = 0; return; }
            }
            _predicted[0] = data[dataOffset];
            _predicted[1] = data[dataOffset + 1];
        }
    }

    // Integer square root: a power-of-two first guess, then Newton iteration.
    internal static ulong IntSqrt(ulong number)
    {
        unchecked
        {
            if (number == 0) return 0;
            ulong act = number, root = 1;
            while (act >= 2) { root *= 2; act /= 4; }
            do { root = (root + number / root) / 2; } while (root * root > number);
            return root;
        }
    }
}

// Geometric normal prediction: sum the cross products of the triangles round the vertex (each proportional to the
// triangle's area times its normal), scale the sum into integer range, apply the encoded flip bit, and convert it to
// octahedral coordinates; the stored correction is added in that space.
/// <summary>MeshPredictionSchemeGeometricNormalDecoder with the triangle-area predictor.</summary>
internal sealed class GeometricNormalPrediction : MeshPrediction
{
    private PointAttr? _pos;
    private int[] _entryToPoint = Array.Empty<int>();
    private readonly OctahedronToolBox _box = new();
    private RAnsBitDecoder _flipDecoder;
    private bool _oneTriangleMode;   // NormalPredictionMode ONE_TRIANGLE (old streams); default TRIANGLE_AREA

    public GeometricNormalPrediction(PredictionTransform t, MeshPredictionData mesh) : base(t, mesh) { }

    public override int NumParentAttributes => 1;

    public override void SetParentAttribute(PointAttr att)
    {
        if (att.Type != 0) throw Corrupt("normal prediction needs a position attribute");
        if (att.Components != 3) throw Corrupt("normal prediction needs 3-component positions");
        _pos = att;
    }

    public override void DecodePredictionData(DracoBuffer buffer)
    {
        Transform.DecodeTransformData(buffer);
        if (buffer.Version < DracoBuffer.V(2, 2))
        {
            byte mode = buffer.ReadByte("normal prediction mode");
            if (mode > 1) throw Corrupt($"unknown normal prediction mode {mode}");
            _oneTriangleMode = mode == 0;
        }
        _flipDecoder.StartDecoding(buffer);
    }

    private void GetPositionForCorner(int corner, out long x, out long y, out long z)
    {
        int vert = Mesh.Table.Vertex(corner);
        int dataId = Mesh.VertexToData[vert];
        int point = _entryToPoint[dataId];
        var pos = _pos!;
        int v = pos.Map == null ? point : pos.Map[point];
        var d = pos.Portable!;
        x = d[v * 3]; y = d[v * 3 + 1]; z = d[v * 3 + 2];
    }

    public override void ComputeOriginalValues(int[] data, int size, int numComponents, int[] entryToPoint)
    {
        if (!_box.SetQuantizationBits(Transform.QuantizationBits)) throw Corrupt("normal prediction without octahedron quantization");
        if (_pos?.Portable == null) throw Corrupt("normal prediction without positions");
        if (numComponents != 2) throw Corrupt("normal prediction needs 2 components");
        _entryToPoint = entryToPoint;
        CheckSize(size, numComponents);
        var d2c = Mesh.DataToCorner;
        var predOct = new int[2];
        for (int dataId = 0; dataId < d2c.Length; dataId++)
        {
            ComputePredictedValue(d2c[dataId], out int n0, out int n1, out int n2);
            _box.CanonicalizeIntegerVector(ref n0, ref n1, ref n2);
            if (_flipDecoder.DecodeNextBit()) { n0 = unchecked(-n0); n1 = unchecked(-n1); n2 = unchecked(-n2); }
            _box.IntegerVectorToQuantizedOctahedralCoords(n0, n1, n2, out predOct[0], out predOct[1]);
            int off = dataId * 2;
            Transform.ComputeOriginalValue(predOct, 0, data, off, data, off);
        }
    }

    private static long AbsSum(long a, long b, long c)
    {
        unchecked
        {
            long result = 0;
            foreach (long v in stackalloc long[] { a, b, c })
            {
                long next = v < 0 ? -v : v;
                if (result > long.MaxValue - next) return long.MaxValue;
                result += next;
            }
            return result;
        }
    }

    private void ComputePredictedValue(int cornerId, out int p0, out int p1, out int p2)
    {
        unchecked
        {
            var table = Mesh.Table;
            GetPositionForCorner(cornerId, out long cx, out long cy, out long cz);
            ulong nx = 0, ny = 0, nz = 0;
            // VertexCornersIterator starting at cornerId.
            int start = cornerId, c = cornerId;
            bool left = true;
            int guard = table.NumCorners + 2;
            while (c >= 0)
            {
                int cNext, cPrev;
                if (_oneTriangleMode) { cNext = CornerTable.Next(cornerId); cPrev = CornerTable.Previous(cornerId); }
                else { cNext = CornerTable.Next(c); cPrev = CornerTable.Previous(c); }
                GetPositionForCorner(cNext, out long ax, out long ay, out long az);
                GetPositionForCorner(cPrev, out long bx, out long by, out long bz);
                ulong u0 = (ulong)(ax - cx), u1 = (ulong)(ay - cy), u2 = (ulong)(az - cz);
                ulong v0 = (ulong)(bx - cx), v1 = (ulong)(by - cy), v2 = (ulong)(bz - cz);
                nx += u1 * v2 - u2 * v1;
                ny += u2 * v0 - u0 * v2;
                nz += u0 * v1 - u1 * v0;
                if (--guard < 0) break;
                if (left)
                {
                    c = table.SwingLeft(c);
                    if (c < 0) { c = table.SwingRight(start); left = false; }
                    else if (c == start) c = -1;
                }
                else c = table.SwingRight(c);
            }
            long sx = (long)nx, sy = (long)ny, sz = (long)nz;
            const long upperBound = 1 << 29;
            if (_oneTriangleMode)
            {
                int absSum = (int)AbsSum(sx, sy, sz);
                if (absSum > upperBound)
                {
                    long quotient = absSum / upperBound;
                    sx /= quotient; sy /= quotient; sz /= quotient;
                }
            }
            else
            {
                long absSum = AbsSum(sx, sy, sz);
                if (absSum > upperBound)
                {
                    long quotient = absSum / upperBound;
                    sx /= quotient; sy /= quotient; sz /= quotient;
                }
            }
            p0 = (int)sx; p1 = (int)sy; p2 = (int)sz;
        }
    }
}

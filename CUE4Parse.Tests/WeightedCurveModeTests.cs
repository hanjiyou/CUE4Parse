using System.Buffers.Binary;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse.UE4.Objects.Engine.Curves;

namespace CUE4Parse.Tests;

public class WeightedCurveModeTests
{
    [Fact]
    public void OriginalWeightedKeyBlockPreservesModesTimesAndInactiveNaNs()
    {
        // Exact 80-byte block from the independently exported HeavyFall raw
        // package at offset 34248. The descriptor's key offset is rebased only.
        var block = Convert.FromHexString("0300030003030000abaa2a3eabaa2a3e5555953f0000a0c00000c0ff0000c0ff00000000c220a0400000a0c000000000000000000000000000000000e7e9f3340000000000000000cccc4c3e00000000");
        var data = new byte[12 + block.Length];
        data[0] = 5; data[1] = 1; data[2] = 4; data[3] = 4;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 3);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 12);
        block.CopyTo(data, 12);
        var keys = new UAnimCurveCompressionCodec_CompressedRichCurve()
            .ConvertCurves(new FSmartName[1], data)[0].FloatCurve.Keys;
        Assert.Equal(3, keys.Length);
        Assert.All(keys, key => Assert.Equal(ERichCurveInterpMode.RCIM_Cubic, key.InterpMode));
        Assert.Equal(ERichCurveTangentWeightMode.RCTWM_WeightedNone, keys[0].TangentWeightMode);
        Assert.Equal(ERichCurveTangentWeightMode.RCTWM_WeightedNone, keys[1].TangentWeightMode);
        Assert.Equal(ERichCurveTangentWeightMode.RCTWM_WeightedBoth, keys[2].TangentWeightMode);
        Assert.Equal(keys[0].Time, keys[1].Time);
        Assert.Equal(-5f, keys[0].Value); Assert.Equal(-5f, keys[1].Value);
        Assert.True(float.IsNaN(keys[0].ArriveTangent));
        Assert.True(float.IsNaN(keys[0].LeaveTangent));
        Assert.Equal(0f, keys[1].LeaveTangent);
        Assert.Equal(0.19999998807907104f, keys[2].ArriveTangentWeight);
    }
}

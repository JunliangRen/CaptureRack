using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CaptureRack.DirectShow.Windows.FireWire.MsTape;
using Xunit;

namespace CaptureRack.UT;

public sealed unsafe class FireWireTransportTests
{
    private struct Source
    {
        public nint* Vtable;
        public int References;
        public int StatusCalls;
        public int AvcCalls;
    }

    [Fact]
    public void ReadsMstapeStatusThroughOriginalComSlotsAndReleasesTheInterface()
    {
        nint* methods = stackalloc nint[10];
        methods[0] = (nint)(delegate* unmanaged[Stdcall]<Source*, Guid*, nint*, int>)&Query;
        methods[1] = (nint)(delegate* unmanaged[Stdcall]<Source*, uint>)&AddRef;
        methods[2] = (nint)(delegate* unmanaged[Stdcall]<Source*, uint>)&Release;
        methods[8] = (nint)(delegate* unmanaged[Stdcall]<Source*, int, int*, int>)&Status;
        methods[9] = (nint)(delegate* unmanaged[Stdcall]<Source*, int, int*, byte*, int>)&Avc;
        var source = new Source { Vtable = methods, References = 1 };
        using (var reader = FireWireTransportReader.Open((nint)(&source)))
        {
            Assert.NotNull(reader);
            Assert.Equal(2, source.References);
            var snapshot = reader.Read();
            Assert.Equal(4, source.StatusCalls);
            Assert.Equal(11, source.AvcCalls);
            Assert.Equal("FwInfoStopped", snapshot.ModeKey);
            Assert.Equal("−12:45:03:26", snapshot.Counter);
            Assert.Equal(15, snapshot.Fields.Count);
            var transport = snapshot.Fields[1];
            Assert.Equal(new FireWireStatusField("FwInfoTransportCode", "75", FireWireReadState.Read, "0x00000000 / 0C20C375"), transport);
            var media = Assert.Single(snapshot.Fields, f => f.Key == "FwInfoMediaLength");
            Assert.Equal(FireWireReadState.Unavailable, media.State);
            var format = Assert.Single(snapshot.Fields, f => f.Key == "FwInfoRecordFormat");
            Assert.Equal(new FireWireStatusField("FwInfoRecordFormat", null, FireWireReadState.Unsupported, "0x80004001 / —"), format);
            var shortPower = Assert.Single(snapshot.Fields, f => f.Key == "FwInfoPower");
            Assert.Equal(FireWireReadState.Unavailable, shortPower.State);
            Assert.Equal("0x00000000 / —", shortPower.Raw);
            var second = reader.Read();
            Assert.Equal(snapshot.Fields.ToArray(), second.Fields.ToArray());
            Assert.Equal(5, source.StatusCalls);
            Assert.Equal(13, source.AvcCalls);
        }
        Assert.Equal(1, source.References);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Query(Source* source, Guid* iid, nint* output)
    {
        if (*iid != new Guid("A03CD5F0-3045-11cf-8C44-00AA006B6814"))
        {
            *output = 0;
            return unchecked((int)0x80004002);
        }
        *output = (nint)source;
        source->References++;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(Source* source) => (uint)++source->References;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(Source* source) => (uint)--source->References;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Status(Source* source, int selector, int* value)
    {
        source->StatusCalls++;
        if (selector == 0x1000 + 500) *value = 4297;
        else if (selector is (0x1000 + 505) or (0x1000 + 511)) *value = 1;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Avc(Source* source, int selector, int* length, byte* data)
    {
        source->AvcCalls++;
        if (selector != 0x1000 + 920 || data[0] != 1)
            return unchecked((int)0x80070057);
        data[0] = 0x0c;
        switch (data[2])
        {
            case 0xd0: data[2] = 0xc3; data[3] = 0x75; break;
            case 0x57: data[4] = 0xa6; data[5] = 3; data[6] = 0x45; data[7] = 0x12; break;
            case 0xb2: *length = 2; break;
            case 0xd2: return unchecked((int)0x80004001);
            default: data[0] = 8; break;
        }
        return 0;
    }
}

using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;
using FilterPhone.Service.Legacy;

namespace FilterPhone.Windows.Tests;

/// <summary>
/// Puts on this PC the kind of persistent network lock the VPN versions (up to 0.9) installed — same provider, sub-layer
/// and filter keys — but blocking only TEST-NET-1 (RFC 5737), so the machine's own network is never affected.
/// Structures: fwpmtypes.h / fwptypes.h, x64.
/// </summary>
internal static unsafe partial class OldNetworkLock
{
    private const uint Persistent = 1, BlockAction = 0x1001, Uint8 = 1, V4Mask = 0x100;
    private static readonly Guid ConnectV4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    private static readonly Guid RemoteAddress = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045");

    public static void Install(int filters)
    {
        Check(FwpmEngineOpen0(null, 10, null, null, out var engine));
        try
        {
            fixed (char* name = "FilterPhone Desktop")
            {
                var display = new Display { Name = name };
                var providerKey = OldVpn.ProviderKey;
                var provider = new Provider { Key = providerKey, Display = display, Flags = Persistent };
                Check(FwpmProviderAdd0(engine, &provider, null));
                var sub = new SubLayer { Key = OldVpn.SubLayerKey, Display = display, Flags = Persistent, ProviderKey = &providerKey, Weight = 0xFFFF };
                Check(FwpmSubLayerAdd0(engine, &sub, null));
                var testNet = stackalloc uint[] { BinaryPrimitives.ReadUInt32BigEndian(IPAddress.Parse("192.0.2.0").GetAddressBytes()), 0xFFFFFF00 };
                var condition = new Condition { Field = RemoteAddress, Value = new Value { Type = V4Mask, Data = (IntPtr)testNet } };
                for (var i = 0; i < filters; i++)
                {
                    var filter = new Filter
                    {
                        Key = OldVpn.FilterKey(i),
                        Display = display,
                        Flags = Persistent,
                        ProviderKey = &providerKey,
                        Layer = ConnectV4,
                        SubLayer = OldVpn.SubLayerKey,
                        Weight = new Value { Type = Uint8, Data = 1 },
                        ConditionCount = 1,
                        Conditions = &condition,
                        Action = BlockAction,
                    };
                    ulong id;
                    Check(FwpmFilterAdd0(engine, &filter, null, &id));
                }
            }
        }
        finally
        {
            _ = FwpmEngineClose0(engine);
        }
    }

    private static void Check(uint code) => Assert.True(code == 0, $"WFP error 0x{code:x8}");

    [StructLayout(LayoutKind.Sequential)]
    private struct Display
    {
        public char* Name;
        public char* Description;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public uint Size;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Value
    {
        public uint Type;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Condition
    {
        public Guid Field;
        public uint Match;
        public Value Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Provider
    {
        public Guid Key;
        public Display Display;
        public uint Flags;
        public Blob Data;
        public IntPtr ServiceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SubLayer
    {
        public Guid Key;
        public Display Display;
        public uint Flags;
        public Guid* ProviderKey;
        public Blob Data;
        public ushort Weight;
    }

    [StructLayout(LayoutKind.Sequential, Size = 200)]
    private struct Filter
    {
        public Guid Key;
        public Display Display;
        public uint Flags;
        public Guid* ProviderKey;
        public Blob Data;
        public Guid Layer;
        public Guid SubLayer;
        public Value Weight;
        public uint ConditionCount;
        public Condition* Conditions;
        public uint Action;
    }

    [LibraryImport("fwpuclnt.dll")]
    private static partial uint FwpmEngineOpen0(char* serverName, uint authnService, void* authIdentity, void* session, out IntPtr engine);

    [LibraryImport("fwpuclnt.dll")]
    private static partial uint FwpmEngineClose0(IntPtr engine);

    [LibraryImport("fwpuclnt.dll")]
    private static partial uint FwpmProviderAdd0(IntPtr engine, Provider* provider, void* sd);

    [LibraryImport("fwpuclnt.dll")]
    private static partial uint FwpmSubLayerAdd0(IntPtr engine, SubLayer* subLayer, void* sd);

    [LibraryImport("fwpuclnt.dll")]
    private static partial uint FwpmFilterAdd0(IntPtr engine, Filter* filter, void* sd, ulong* id);
}

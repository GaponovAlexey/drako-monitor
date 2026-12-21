using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.ComponentModel;

// Windows x64, fwpmtypes.h. One private sublayer. Soft permits never override
// another firewall's blocks. The transaction publishes all filters together.
static class TunnelLock {
    const string Api="fwpuclnt.dll";
    static Guid group=new Guid("9130ae84-b16e-4de7-9017-ca7808914400");
    static readonly Guid v4=new Guid("09e61aea-d214-46e2-9b21-b26b0b2f28c8");
    static readonly Guid v6=new Guid("e1735bde-013f-4655-b351-a49e15762df0");
    static Guid Key(int n)=>new Guid("9130ae84-b16e-4de7-9017-ca78089144"+n.ToString("x2"));
    [StructLayout(LayoutKind.Explicit,Size=72)] struct Layer {
        [FieldOffset(0)] public Guid key;
        [FieldOffset(16)] public IntPtr name;
        [FieldOffset(32)] public uint flags;
        [FieldOffset(64)] public ushort weight;
    }
    [StructLayout(LayoutKind.Explicit,Size=40)] struct Match {
        [FieldOffset(0)] public Guid field;
        [FieldOffset(16)] public uint op;
        [FieldOffset(24)] public uint type;
        [FieldOffset(32)] public long data;
        public Match(string id,uint kind,long value,uint compare=0):this(){
            field=new Guid(id);type=kind;data=value;op=compare;
        }
    }
    [StructLayout(LayoutKind.Explicit,Size=200)] struct Filter {
        [FieldOffset(0)] public Guid key;
        [FieldOffset(16)] public IntPtr name;
        [FieldOffset(32)] public uint flags;
        [FieldOffset(64)] public Guid layer;
        [FieldOffset(80)] public Guid sub;
        [FieldOffset(96)] public uint type;
        [FieldOffset(104)] public byte priority;
        [FieldOffset(112)] public uint count;
        [FieldOffset(120)] public IntPtr conditions;
        [FieldOffset(128)] public uint action;
    }
    [DllImport(Api)] static extern uint FwpmEngineOpen0(IntPtr server,uint auth,IntPtr identity,IntPtr session,out IntPtr handle);
    [DllImport(Api)] static extern uint FwpmEngineClose0(IntPtr handle);
    [DllImport(Api)] static extern uint FwpmTransactionBegin0(IntPtr h,uint flags);
    [DllImport(Api)] static extern uint FwpmTransactionCommit0(IntPtr h);
    [DllImport(Api)] static extern uint FwpmTransactionAbort0(IntPtr h);
    [DllImport(Api)] static extern uint FwpmSubLayerAdd0(IntPtr h,ref Layer layer,IntPtr security);
    [DllImport(Api)] static extern uint FwpmSubLayerDeleteByKey0(IntPtr h,ref Guid key);
    [DllImport(Api)] static extern uint FwpmFilterAdd0(IntPtr h,ref Filter filter,IntPtr security,out ulong id);
    [DllImport(Api)] static extern uint FwpmFilterDeleteByKey0(IntPtr h,ref Guid key);
    [DllImport("iphlpapi.dll")] static extern uint ConvertInterfaceGuidToLuid(ref Guid guid,out long luid);
    static void Check(uint code){if(code!=0)throw new Win32Exception((int)code);}
    public static void Apply(NetworkInterface tap,string endpoint,bool switching=false){
        Check(FwpmEngineOpen0(IntPtr.Zero,10,IntPtr.Zero,IntPtr.Zero,out var h));
        var name=Marshal.StringToHGlobalUni("Drako Monitor VPN");
        var iface=Marshal.AllocHGlobal(8);
        try{
            Check(FwpmTransactionBegin0(h,0));
            // Replace the previous rules within the same transaction. No visible
            // interval between the old lock and the one used for the handoff.
            {
                for(int i=1;i<=10;i++){
                    var k=Key(i);
                    uint r=FwpmFilterDeleteByKey0(h,ref k);
                    if(r!=0x80320003)Check(r);
                }
                var result=FwpmSubLayerDeleteByKey0(h,ref group);
                if(result!=0x80320007)Check(result);
            }
            if(tap!=null){
                var guid=Guid.Parse(tap.Id);
                Check(ConvertInterfaceGuidToLuid(ref guid,out long luid));
                Marshal.WriteInt64(iface,luid);
                var layer=new Layer{key=group,name=name,flags=1,weight=150};
                Check(FwpmSubLayerAdd0(h,ref layer,IntPtr.Zero));
                void Add(int n,Guid family,params Match[] matches){
                    var pinned=GCHandle.Alloc(matches,GCHandleType.Pinned);
                    try{
                        var f=new Filter{key=Key(n),name=name,flags=1,layer=family,sub=group,
                            type=1,priority=(byte)(matches.Length==0?1:10),count=(uint)matches.Length,
                            conditions=matches.Length==0?IntPtr.Zero:pinned.AddrOfPinnedObject(),
                            action=matches.Length==0?0x1001u:0x1002u};
                        Check(FwpmFilterAdd0(h,ref f,IntPtr.Zero,out _));
                    }finally{pinned.Free();}
                }
                var loop=new Match("632ce23b-5167-435c-86d7-e903684aa80c",3,1,6);
                var tunnel=new Match("4cd62a49-59c3-4969-b7f3-bda5d32890a4",4,iface.ToInt64());
                var udp=new Match("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7",1,17);
                const string port="c35a604d-d22b-4e1a-91b4-68f674ee674b";
                uint ip=(uint)IPAddress.NetworkToHostOrder(BitConverter.ToInt32(IPAddress.Parse(endpoint).GetAddressBytes(),0));
                Add(1,v4,loop);Add(2,v4,tunnel);
                Add(3,v4,udp,new Match("b235ae9a-1d64-49b8-a44c-5ff3d9095045",3,ip),new Match(port,2,1194));
                Add(4,v4,udp,new Match("0c1ba1af-5765-453f-af22-a8f791ac775b",2,68),new Match(port,2,67));
                Add(5,v4);
                Add(6,v6,loop);Add(7,v6,tunnel);Add(8,v6);
                if(switching){
                    Add(9,new Guid("a82acc24-4ee1-4ee1-b465-fd1d25cb10a4"));
                    Add(10,new Guid("7b964818-19c7-493a-b71f-832c3684d28c"));
                }
            }
            Check(FwpmTransactionCommit0(h));
        }catch{FwpmTransactionAbort0(h);throw;}
        finally{FwpmEngineClose0(h);Marshal.FreeHGlobal(iface);Marshal.FreeHGlobal(name);}
    }
}

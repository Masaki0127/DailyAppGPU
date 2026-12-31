using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DailyAppGPU
{
    // Neither the display cable nor the first adapter in power-saving order identifies the iGPU.
    internal static class AdapterTypes
    {
        [ComImport, Guid("78ee5945-c36e-4b13-a669-005dd11c0f06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFactory
        {
            void CreateAdapterList(uint count,ref Guid attributes,ref Guid iid,out IList list);
        }
        [ComImport, Guid("526c7776-40e9-459b-b711-f32ad76dfc28"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IList
        {
            void GetAdapter(uint index,ref Guid iid,out IAdapter adapter);
            [PreserveSig] uint GetAdapterCount();
        }
        [ComImport, Guid("f0db4c7f-fe5a-42a2-bd62-f2a6cf6fc83e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAdapter
        {
            [PreserveSig] byte IsValid();
            [PreserveSig] byte IsAttributeSupported(ref Guid attribute);
            [PreserveSig] byte IsPropertySupported(uint property);
            [PreserveSig] int GetProperty(uint property,UIntPtr bytes,IntPtr value);
        }
        [DllImport("dxcore.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int DXCoreCreateAdapterFactory(ref Guid iid,out IFactory factory);

        [DllImport("d3d12.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int D3D12CreateDevice([MarshalAs(UnmanagedType.IUnknown)]object adapter,
            uint level,ref Guid iid,out IntPtr device);
        [StructLayout(LayoutKind.Sequential)]
        struct Architecture { public int Node,TileBased,Uma,Coherent,Isolated; }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int CheckFeature(IntPtr self,uint feature,ref Architecture data,uint size);

        // Some drivers mark even an APU as discrete. Also check the unified memory architecture.
        static bool? IsUma(IAdapter adapter)
        {
            Guid iid=new Guid("189819f1-1db6-4b57-be54-1821339b85f7");
            IntPtr device;
            if(D3D12CreateDevice(adapter,0xb000,ref iid,out device)<0) return null;
            try
            {
                // ID3D12Device::CheckFeatureSupport, D3D12_FEATURE_ARCHITECTURE1.
                IntPtr entry=Marshal.ReadIntPtr(Marshal.ReadIntPtr(device),13*IntPtr.Size);
                var check=(CheckFeature)Marshal.GetDelegateForFunctionPointer(entry,typeof(CheckFeature));
                var data=new Architecture();
                if(check(device,16,ref data,(uint)Marshal.SizeOf(data))<0) return null;
                return data.Uma!=0;
            }
            finally { Marshal.Release(device); }
        }

        internal static void Describe(List<Adapter> adapters)
        {
            Guid graphics=new Guid("8c47866b-7583-450d-f0f0-6bada895af4b");
            Guid factoryId=typeof(IFactory).GUID,listId=typeof(IList).GUID,adapterId=typeof(IAdapter).GUID;
            IFactory factory=null;
            IList list=null;
            IntPtr buffer=Marshal.AllocHGlobal(16);
            try
            {
                if(DXCoreCreateAdapterFactory(ref factoryId,out factory)<0) return;
                factory.CreateAdapterList(1,ref graphics,ref listId,out list);
                uint count=list.GetAdapterCount();
                for(uint i=0;i<count;i++)
                {
                    IAdapter adapter=null;
                    try
                    {
                        list.GetAdapter(i,ref adapterId,out adapter);
                        // HardwareID (vendor, device, subsystem, revision), then IsIntegrated.
                        if(adapter.GetProperty(3,(UIntPtr)16,buffer)<0) continue;
                        string key=String.Format("{0:X}&{1:X}&{2:X}",Marshal.ReadInt32(buffer),
                            Marshal.ReadInt32(buffer,4),Marshal.ReadInt32(buffer,8));
                        foreach(var d in adapters)
                        {
                            if(d.Id!=key) continue;
                            bool? integrated=adapter.GetProperty(12,(UIntPtr)1,buffer)>=0 ?
                                (bool?)(Marshal.ReadByte(buffer)!=0) : null;
                            d.Integrated=integrated==true ? true : (IsUma(adapter) ?? integrated);
                        }
                    }
                    finally { if(adapter!=null) Marshal.ReleaseComObject(adapter); }
                }
            }
            // Older drivers can omit this optional classification. Keep the device name.
            catch(COMException) {}
            catch(DllNotFoundException) {}
            catch(EntryPointNotFoundException) {}
            finally
            {
                Marshal.FreeHGlobal(buffer);
                if(list!=null) Marshal.ReleaseComObject(list);
                if(factory!=null) Marshal.ReleaseComObject(factory);
            }
        }
    }
}

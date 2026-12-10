using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Modbus
{
    using System;
    using System.Collections.Generic;

    public class PlcConfiguration
    {
        public SystemSettings? SystemSettings { get; set; }
        public List<DeviceConfig>? Devices { get; set; }
    }

    public class SystemSettings
    {
        public int PollingIntervalMs { get; set; }
        public int ReconnectDelayMs { get; set; }
    }

    public class DeviceConfig
    {
        public string DeviceId { get; set; }
        public string Brand { get; set; }
        public string Model { get; set; }
        public string IpAddress { get; set; }
        public int Port { get; set; }
        public byte SlaveId { get; set; }
        public int TimeoutMs { get; set; }
        public ProtocolSettings? ProtocolSettings { get; set; }
        public List<TagConfig>? Tags { get; set; }
    }

    public class ProtocolSettings
    {
        public bool IsOneBasedAddress { get; set; } = true;
        public int HoldingRegisterOffset { get; set; }
        public int CoilOffset { get; set; }
        public string ByteOrder { get; set; } = string.Empty; // "ABCD", "CDAB", "BADC", "DCBA"
    }

    public class TagConfig
    {
        public string TagName { get; set; }
        public string Description { get; set; }
        public string RegisterType { get; set; } // "HoldingRegister", "InputRegister", "Coil", "DiscreteInput"
        public int RawAddress { get; set; }
        public string DataType { get; set; }     // "Bool", "Int16", "UInt16", "Int32", "UInt32", "Float32"
        public double Scale { get; set; } = 1.0;
        public double Offset { get; set; } = 0.0;
        public string Access { get; set; }
        // 新增：要寫入虛擬 PLC (Port 502) 的目標位址 (若為 null 代表不對外轉發)
        public ushort? TargetAddress { get; set; }
    }
}

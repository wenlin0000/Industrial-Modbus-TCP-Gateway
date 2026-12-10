using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Modbus
{
    public static class ModbusDataConverter
    {
        /// <summary>
        /// 計算 NModbus 實際使用的 0-based 協定起始位址
        /// </summary>
        public static ushort GetProtocolAddress(TagConfig tag, ProtocolSettings protocol)
        {
            int offset = tag.RegisterType.Contains("Register")
                ? protocol.HoldingRegisterOffset
                : protocol.CoilOffset;

            int finalAddress = protocol.IsOneBasedAddress
                ? tag.RawAddress - offset
                : tag.RawAddress + offset;

            if (finalAddress < 0 || finalAddress > 65535)
                throw new ArgumentOutOfRangeException($"Tag [{tag.TagName}] 換算後的位址 ({finalAddress}) 超出合法範圍。");

            return (ushort)finalAddress;
        }

        /// <summary>
        /// 解析暫存器陣列並套用工程單位換算 (Scale & Offset)
        /// </summary>
        public static object ParseRegisters(ushort[] rawRegisters, TagConfig tag, string byteOrder)
        {
            switch (tag.DataType)
            {
                case "Int16":
                    return (short)rawRegisters[0] * tag.Scale + tag.Offset;

                case "UInt16":
                    return rawRegisters[0] * tag.Scale + tag.Offset;

                case "Int32":
                    byte[] intBytes = ReorderBytes(rawRegisters[0], rawRegisters[1], byteOrder);
                    int intVal = BitConverter.ToInt32(intBytes, 0);
                    return intVal * tag.Scale + tag.Offset;

                case "UInt32":
                    byte[] uintBytes = ReorderBytes(rawRegisters[0], rawRegisters[1], byteOrder);
                    uint uintVal = BitConverter.ToUInt32(uintBytes, 0);
                    return uintVal * tag.Scale + tag.Offset;

                case "Float32":
                    byte[] floatBytes = ReorderBytes(rawRegisters[0], rawRegisters[1], byteOrder);
                    float floatVal = BitConverter.ToSingle(floatBytes, 0);
                    return Math.Round(floatVal * tag.Scale + tag.Offset, 4);

                default:
                    throw new NotSupportedException($"不支援的資料型態: {tag.DataType}");
            }
        }

        /// <summary>
        /// 根據 ByteOrder 調整 4 個位元組的順序，輸出符合 C# (Little-Endian) BitConverter 的陣列
        /// </summary>
        private static byte[] ReorderBytes(ushort reg0, ushort reg1, string byteOrder)
        {
            // 拆解出原始網路傳輸的 4 個 Byte (Big-Endian 順序: A B C D)
            byte A = (byte)(reg0 >> 8);
            byte B = (byte)(reg0 & 0xFF);
            byte C = (byte)(reg1 >> 8);
            byte D = (byte)(reg1 & 0xFF);

            // C# 的 BitConverter 在 x86/x64 架構下預設採用 Little-Endian (DCBA) 解析
            return byteOrder.ToUpper() switch
            {
                "ABCD" => new byte[] { D, C, B, A }, // 標準 Big-Endian (西門子、施耐德)
                "CDAB" => new byte[] { B, A, D, C }, // Word-Swap (台達、三菱、永宏最常見)
                "BADC" => new byte[] { C, D, A, B }, // Byte-Swap
                "DCBA" => new byte[] { A, B, C, D }, // 標準 Little-Endian
                _ => throw new ArgumentException($"無效的 ByteOrder 設定: {byteOrder}")
            };
        }
    }
}

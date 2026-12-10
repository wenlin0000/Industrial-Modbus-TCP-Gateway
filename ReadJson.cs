using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Modbus
{
    using System;
    using System.IO;
    using System.Net.Sockets;
    using System.Text.Json;
    using System.Threading.Tasks;
    using NModbus;

    class Program
    {
        static async Task Main()
        {
            // 1. 讀取並解析 JSON 設定檔
            string jsonString = await File.ReadAllTextAsync("plc_config.json");
            var config = JsonSerializer.Deserialize<PlcConfiguration>(jsonString);

            var factory = new ModbusFactory();

            // 2. 針對設定檔中的每一台 PLC 進行資料採集
            if (config?.Devices != null)
            {
                foreach (var device in config.Devices)
                {
                    Console.WriteLine($"=== 開始連線設備: {device.DeviceId} ({device.Brand} {device.Model}) ===");
                    try
                    {
                        using var tcpClient = new TcpClient();
                        tcpClient.ReceiveTimeout = device.TimeoutMs;
                        tcpClient.SendTimeout = device.TimeoutMs;

                        await tcpClient.ConnectAsync(device.IpAddress, device.Port);
                        IModbusMaster master = factory.CreateMaster(tcpClient);

                        foreach (var tag in device.Tags)
                        {
                            ushort address = ModbusDataConverter.GetProtocolAddress(tag, device.ProtocolSettings);

                            if (tag.RegisterType == "Coil")
                            {
                                bool[] coils = await master.ReadCoilsAsync(device.SlaveId, address, 1);
                                Console.WriteLine($"[{tag.TagName}] ({tag.Description}): {coils[0]}");
                            }
                            else if (tag.RegisterType == "HoldingRegister")
                            {
                                // 32位元資料需連續讀取 2 個暫存器，16位元讀取 1 個
                                ushort count = (tag.DataType is "Int32" or "UInt32" or "Float32") ? (ushort)2 : (ushort)1;
                                ushort[] registers = await master.ReadHoldingRegistersAsync(device.SlaveId, address, count);

                                object parsedValue = ModbusDataConverter.ParseRegisters(registers, tag, device.ProtocolSettings.ByteOrder);
                                Console.WriteLine($"[{tag.TagName}] ({tag.Description}): {parsedValue}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[錯誤] 設備 {device.DeviceId} 通訊失敗: {ex.Message}");
                    }
                }
            }
        }
    }
}

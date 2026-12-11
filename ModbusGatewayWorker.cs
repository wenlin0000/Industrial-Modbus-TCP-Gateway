using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NModbus;
using System;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks;

namespace Modbus
{
    public class ModbusGatewayWorker : BackgroundService
    {
        private readonly ILogger<ModbusGatewayWorker> _logger;
        private VirtualPlcServer? _virtualPlc;
        // 在 ModbusGatewayWorker 類別中儲存連線中的設備與通訊鎖
        private readonly ConcurrentDictionary<string, (IModbusMaster Master, SemaphoreSlim Lock)> _activeMasters = new();
        private async Task ForwardWriteToPlcAsync(PlcConfiguration config, ushort virtualAddr, ushort rawWrittenValue)
        {
            // 1. 根據虛擬 PLC 位址反查對應的設備與點位設定 (僅允許 ReadWrite 點位)
            foreach (var device in config.Devices)
            {
                var tag = device.Tags.FirstOrDefault(t => t.TargetAddress == virtualAddr && t.Access == "ReadWrite");
                if (tag == null || !_activeMasters.TryGetValue(device.DeviceId, out var conn)) continue;

                await conn.Lock.WaitAsync();
                try
                {
                    ushort plcAddr = ModbusDataConverter.GetProtocolAddress(tag, device.ProtocolSettings);
                    // 反向換算倍率 (例如 SCADA 寫入 150，若 Scale=0.1 則還原為 1500 寫入 PLC)
                    ushort plcValue = (ushort)Math.Round((rawWrittenValue - tag.Offset) / tag.Scale);
                    await conn.Master.WriteSingleRegisterAsync(device.SlaveId, plcAddr, plcValue);
                    _logger.LogInformation($"[控制下發] 虛擬位址 {virtualAddr} 數值={rawWrittenValue} -> 寫入 {device.DeviceId} 位址 {plcAddr} ({plcValue})");
                }
                finally
                {
                    conn.Lock.Release();
                }
            }
        }

        public ModbusGatewayWorker(ILogger<ModbusGatewayWorker> logger)
        {
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Modbus 通訊閘道服務正在啟動...");

            // 1. 讀取 JSON 設定檔
            string jsonString = await File.ReadAllTextAsync("plc_config.json", stoppingToken);
            var config = JsonSerializer.Deserialize<PlcConfiguration>(jsonString);

            // 2. 啟動對上層 SCADA 的虛擬 Modbus Server
            _virtualPlc = new VirtualPlcServer(port: 502, slaveId: 1);
            // 這一行就是「事件接線」，負責把 VirtualPlcServer 的事件連接到 ForwardWriteToPlcAsync
            // 加上 try-catch 確保寫入失敗時會印出錯誤原因
            _virtualPlc.OnExternalRegisterWritten += async (addr, val) =>
            {
                try
                {
                    await ForwardWriteToPlcAsync(config, addr, val);
                }
                catch (Exception ex)
                {
                    _logger.LogError($"[控制下發失敗] 位址 {addr} 寫入異常: {ex.Message}");
                }
            };
            _virtualPlc.Start();

            // 3. 為每一台實體 PLC 啟動獨立的非同步採集任務 (互不干擾)
            var deviceTasks = config.Devices.Select(device =>
                RunDevicePollingLoopAsync(device, config.SystemSettings, stoppingToken)
            ).ToList();

            // 等待所有任務直到服務收到停止訊號
            await Task.WhenAll(deviceTasks);
        }

        /// <summary>
        /// 單台 PLC 的獨立生命週期迴圈 (內含自動重連與資源清理機制)
        /// </summary>
        private async Task RunDevicePollingLoopAsync(
            DeviceConfig device,
            SystemSettings sysSettings,
            CancellationToken stoppingToken)
        {
            // 啟動時預先計算好該台設備的最佳化批次讀取區塊
            var optimizedBlocks = ModbusBlockOptimizer.BuildOptimizedBlocks(device);
            var factory = new ModbusFactory();

            TcpClient tcpClient = null;
            IModbusMaster master = null;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // 狀態檢查：若尚未連線或已斷線，執行重連程序
                    if (tcpClient == null || !tcpClient.Connected)
                    {
                        // 徹底釋放舊的 Socket 資源，防止記憶體洩漏與 Port 佔用
                        master?.Dispose();
                        tcpClient?.Dispose();

                        _logger.LogWarning($"[{device.DeviceId}] 嘗試連線至 {device.IpAddress}:{device.Port}...");

                        tcpClient = new TcpClient
                        {
                            ReceiveTimeout = device.TimeoutMs,
                            SendTimeout = device.TimeoutMs
                        };

                        // 使用具備逾時與取消權杖的 ConnectAsync (.NET 6+ 內建支援)
                        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                        connectCts.CancelAfter(device.TimeoutMs);

                        await tcpClient.ConnectAsync(device.IpAddress, device.Port, connectCts.Token);
                        master = factory.CreateMaster(tcpClient);
                        // 【位置 1：連線成功後】將新的 master 與專屬通訊鎖存入字典
                        _activeMasters[device.DeviceId] = (master, new SemaphoreSlim(1, 1));

                        _logger.LogInformation($"[{device.DeviceId}] 連線成功！開始批次採集 ({optimizedBlocks.Count} 個區塊)。");
                    }

                    // 執行批次讀取並將數據寫入虛擬 PLC 供 SCADA 讀取
                    // 【位置 2：執行讀取前】取得這台設備的通訊鎖，避免與寫入指令搶用同一條連線
                    if (_activeMasters.TryGetValue(device.DeviceId, out var conn))
                    {
                        await conn.Lock.WaitAsync(stoppingToken);
                        try
                        {
                            await PollDeviceAndForwardAsync(master, device, optimizedBlocks);
                        }
                        finally
                        {
                            conn.Lock.Release();
                        }
                    }
                    // 正常輪詢間隔等待
                    await Task.Delay(sysSettings.PollingIntervalMs, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // 服務正常關閉，跳出迴圈
                    break;
                }
                catch (Exception ex)
                {
                    // 發生網路斷線、Socket 異常或讀取逾時
                    _logger.LogError($"[{device.DeviceId}] 通訊中斷 ({ex.Message})，將於 {sysSettings.ReconnectDelayMs}ms 後重試...");

                    // 強制銷毀異常連線，確保下次迴圈重新建立乾淨的 TcpClient
                    master?.Dispose();
                    master = null;
                    tcpClient?.Dispose();
                    tcpClient = null;

                    // 等待重連冷卻時間，避免網路斷線時瘋狂重試佔滿 CPU
                    await Task.Delay(sysSettings.ReconnectDelayMs, stoppingToken);
                }
            }

            // 服務停止時清理最後殘留的連線
            // 服務關閉時清理資源
            _activeMasters.TryRemove(device.DeviceId, out _);
            master?.Dispose();
            tcpClient?.Dispose();
        }
        private async Task PollDeviceAndForwardAsync(
            IModbusMaster master,
            DeviceConfig device,
            List<ReadBlock> blocks)
        {
            foreach (var block in blocks)
            {
                if (block.RegisterType == "HoldingRegister")
                {
                    // 1. 一次抓取整個連續區塊的暫存器
                    ushort[] rawBlockData = await master.ReadHoldingRegistersAsync(
                        device.SlaveId, block.StartAddress, block.Count);

                    foreach (var tagItem in block.Tags)
                    {
                        // 2. 切出該點位所需的 1 或 2 個暫存器並解析數值 (這裡定義了 finalValue)
                        int relativeIndex = tagItem.ProtocolAddress - block.StartAddress;
                        ushort[] slice = new ushort[tagItem.Length];
                        Array.Copy(rawBlockData, relativeIndex, slice, 0, tagItem.Length);

                        object finalValue = ModbusDataConverter.ParseRegisters(
                            slice, tagItem.Config, device.ProtocolSettings.ByteOrder);

                        // 3. 自動轉發寫入虛擬 PLC (供上層 SCADA / ICDT Client 讀取)
                        if (tagItem.Config.TargetAddress.HasValue)
                        {
                            ushort targetAddr = tagItem.Config.TargetAddress.Value;
                            _logger.LogInformation($"[轉發] {tagItem.Config.TagName} 數值={finalValue} -> 寫入虛擬PLC位址 {targetAddr}");

                            if (tagItem.Config.DataType == "Float32" || tagItem.Config.Scale != 1.0)
                            {
                                _virtualPlc.UpdateHoldingRegisterFloat32(targetAddr, Convert.ToSingle(finalValue));
                            }
                            else
                            {
                                _virtualPlc.UpdateHoldingRegister(targetAddr, Convert.ToUInt16(finalValue));
                            }
                        }
                    }
                }
                else if (block.RegisterType == "Coil")
                {
                    // 1. 一次抓取整個連續區塊的線圈
                    bool[] rawCoilData = await master.ReadCoilsAsync(
                        device.SlaveId, block.StartAddress, block.Count);

                    foreach (var tagItem in block.Tags)
                    {
                        int relativeIndex = tagItem.ProtocolAddress - block.StartAddress;
                        bool state = rawCoilData[relativeIndex];

                        // 2. 自動轉發線圈狀態至虛擬 PLC
                        if (tagItem.Config.TargetAddress.HasValue)
                        {
                            ushort targetAddr = tagItem.Config.TargetAddress.Value;
                            _logger.LogInformation($"[轉發] {tagItem.Config.TagName} 狀態={state} -> 寫入虛擬PLC線圈 {targetAddr}");
                            _virtualPlc.UpdateCoil(targetAddr, state);
                        }
                    }
                }
            }
        }

        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("正在停止 Modbus 通訊閘道服務...");
            _virtualPlc?.Stop();
            return base.StopAsync(cancellationToken);
        }
        public override void Dispose()
        {
            _virtualPlc = null;
            base.Dispose();
        }
    }
}

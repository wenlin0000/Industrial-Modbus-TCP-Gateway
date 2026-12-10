# Industrial Modbus TCP Gateway (.NET Worker Service)

一套專為工業自動化現場設計的 C# 跨廠牌 Modbus TCP 通訊閘道器。本系統作為資料採集與協定轉換中樞，能同時連線多台不同廠牌的底層實體 PLC 讀取生產數據，經過位址換算、高低位元重組與工程單位轉換後，透過內建的虛擬 Modbus TCP Server（Port 502）統一提供給上層 SCADA 系統讀取，並支援雙向控制指令下發。

---

## 系統架構與資料流

```text
[底層實體 PLC 群]                 [C# Industrial Modbus Gateway]               [上層監控與圖控]
Delta / Siemens / Mitsubishi  --->  1. 多設備平行獨立輪詢 (Task.WhenAll)
(Modbus TCP Port 502 / 5020)        2. 自動批次合併讀取 (Block Read)
                                    3. 位址偏移與 ByteOrder (ABCD/CDAB) 轉換
                                    4. 虛擬 PLC 記憶體維護 (Port 502)  --->  SCADA / HMI / Client
                                    5. 外部寫入事件攔截與排隊轉發      <---  控制指令下發 (Write)
```

---

## 核心功能特色

* **設定檔驅動（Configuration-Driven）**：透過 `plc_config.json` 統一管理所有 PLC 連線參數與點位，支援 `0-based` 與 `1-based`（`40001` 制）位址換算，更換機型無需重新編譯程式碼。
* **多廠牌位元組重組（ByteOrder）**：內建 `ABCD`（Big-Endian）、`CDAB`（Word-Swap）、`BADC` 與 `DCBA` 轉換引擎，完美解析跨廠牌 32-bit 浮點數（`Float32`）與整數（`Int32` / `UInt32`）。
* **自動批次合併讀取（Block Read）**：啟動時自動將位址相近的零散點位打包為連續讀取區段（預設上限 120 Registers、最大允許空洞 15），大幅降低網路來回延遲。
* **雙向讀寫控制轉發**：透過虛擬 PLC 記憶體的寫入事件攔截與 `SemaphoreSlim` 執行緒鎖排隊機制，安全地將上層 SCADA 修改的 `ReadWrite` 點位數值反向換算並寫回底層實體 PLC。
* **高可靠度背景服務與日誌輪替**：基於 `.NET Worker Service` 封裝，支援註冊為 Windows 系統服務開機自動啟動；每台 PLC 具備獨立斷線重連迴圈，並整合 `Serilog` 每日自動切檔與 30 天保留清理機制。

---

## 開發環境與 NuGet 相依套件

* **執行環境**：.NET 8.0 或 .NET 10.0
* **必裝 NuGet 套件**：
  * `NModbus`（Modbus TCP Client 與虛擬 Slave Server 核心通訊）
  * `Microsoft.Extensions.Hosting.WindowsServices`（Windows 背景服務生命週期支援）
  * `Serilog.Extensions.Hosting`（結構化日誌主機整合）
  * `Serilog.Sinks.File`（按日輪替與容量限制之本地檔案日誌）

安裝指令範例：
```bash
dotnet add package NModbus
dotnet add package Microsoft.Extensions.Hosting.WindowsServices
dotnet add package Serilog.Extensions.Hosting
dotnet add package Serilog.Sinks.File
```

---

## 專案檔案結構

```text
IndustrialModbusGateway/
├── Program.cs                  # 程式進入點、Serilog 日誌與 Windows 服務註冊設定
├── ModbusGatewayWorker.cs      # 核心背景服務、多設備平行輪詢、斷線重連與雙向寫入轉發
├── VirtualPlcServer.cs         # 虛擬 Modbus TCP Server 封裝與外部寫入事件攔截
├── ModbusBlockOptimizer.cs     # 自動批次合併讀取 (Block Read) 分組演算法
├── ModbusDataConverter.cs      # 位址偏移計算、ByteOrder 重組與 Scale/Offset 換算引擎
├── PlcConfiguration.cs         # 對應 JSON 設定檔的強型別資料模型 (POCO)
├── plc_config.json             # 設備連線、通訊協定與點位映射設定檔（需設為永遠複製至輸出目錄）
└── logs/                       # 執行期自動產生的每日系統日誌目錄 (gateway-YYYYMMDD.log)
```

---

## 設定檔說明 (`plc_config.json`)

請務必在 Visual Studio 中將 `plc_config.json` 的屬性「複製到輸出目錄」設為 **永遠複製（Copy always）**。

```json
{
  "SystemSettings": {
    "PollingIntervalMs": 1000,
    "ReconnectDelayMs": 5000
  },
  "Devices": [
    {
      "DeviceId": "PLC_01_LineA",
      "Brand": "Delta",
      "Model": "DVP-14SS2",
      "IpAddress": "192.168.1.10",
      "Port": 502,
      "SlaveId": 1,
      "TimeoutMs": 1500,
      "ProtocolSettings": {
        "IsOneBasedAddress": false,
        "HoldingRegisterOffset": 4096,
        "CoilOffset": 2048,
        "ByteOrder": "CDAB"
      },
      "Tags": [
        {
          "TagName": "Motor_Speed_RPM",
          "Description": "主馬達轉速 (對應 D0)",
          "RegisterType": "HoldingRegister",
          "RawAddress": 0,
          "DataType": "Int16",
          "Scale": 1.0,
          "Offset": 0.0,
          "Access": "ReadWrite",
          "TargetAddress": 0
        },
        {
          "TagName": "Boiler_Temp_C",
          "Description": "鍋爐溫度浮點數 (對應 D10~D11)",
          "RegisterType": "HoldingRegister",
          "RawAddress": 10,
          "DataType": "Float32",
          "Scale": 1.0,
          "Offset": 0.0,
          "Access": "ReadOnly",
          "TargetAddress": 2
        }
      ]
    }
  ]
}
```

### 關鍵參數對照表

| 參數名稱 | 說明 | 範例與注意事項 |
| :--- | :--- | :--- |
| `IsOneBasedAddress` | 原始手冊位址是否從 1（或 40001）起算 | `true` 時公式為 `RawAddress - Offset`；`false` 時為 `RawAddress + Offset` |
| `HoldingRegisterOffset` | 保持暫存器位址偏移基準值 | 台達 DVP 系列填 `4096`（`0x1000`）；西門子 40001 制填 `40001`；標準 0 基底填 `0` |
| `ByteOrder` | 32 位元資料之高低位元組排列順序 | `ABCD`（西門子/施耐德）、`CDAB`（台達/三菱/永宏）、`BADC`、`DCBA` |
| `Scale` / `Offset` | 工程單位線性換算（`數值 × Scale + Offset`） | PLC 存 `256` 代表 `25.6°C` 時，設定 `Scale: 0.1` 即可自動還原為浮點數 |
| `Access` | 點位讀寫權限控制 | 設為 `"ReadWrite"` 才允許上層 SCADA 反向寫回 PLC；`"ReadOnly"` 則阻擋寫入 |
| `TargetAddress` | 轉發寫入本機虛擬 PLC 的 0-based 目標位址 | 設為 `2` 代表對應 SCADA 的 `40003`；若為 `null` 則不對外轉發 |

---

## 本機單機測試指南（無實體 PLC 環境）

使用免費工具 **ICDT MODBUS TCP Server** 與 **ICDT MODBUS TCP Client** 即可在單機完成完整雙向驗證：

1. **啟動模擬實體 PLC**：開啟 **ICDT MODBUS TCP Server**，將 Port 設為 **`5020`**（避開 C# 虛擬 PLC 的 502 埠），點擊啟動監聽，並在 UID 1 的 `Reg 0` 輸入 `1500`、`Reg 1` 輸入 `250`。
2. **調整測試設定檔**：將 `plc_config.json` 設備 IP 改為 `127.0.0.1`、Port 改為 `5020`、`HoldingRegisterOffset` 設為 `0`、`ByteOrder` 設為 `ABCD`。
3. **以系統管理員啟動 C# 程式**：由於監聽 `Port 502` 需要系統權限，請以「系統管理員身分」啟動 Visual Studio 或執行檔。
4. **驗證向上讀取（PLC -> SCADA）**：開啟 **ICDT MODBUS TCP Client** 連線至 `127.0.0.1:502`（UID 1），讀取位址 0 起算之暫存器，確認第 1 格顯示 `1500`，第 3~4 格（Float 格式）顯示 `25.0`。
5. **驗證向下控制（SCADA -> PLC）**：在 ICDT Client 第 1 格修改數值為 `1800` 並執行寫入，確認 `logs/gateway-.log` 出現 `[控制下發]` 紀錄，且 ICDT Server 的 `Reg 0` 同步變更為 `1800`。

---

## Windows 服務正式部署指令

發佈專案（`dotnet publish -c Release`）後，請以 **系統管理員身分** 開啟命令提示字元（CMD）執行以下指令：

1. **註冊為開機自動啟動服務**（注意 `binPath=` 等號後方必須保留一個空格）：
   ```cmd
   sc create "IndustrialModbusGatewayService" binPath= "C:\Services\ModbusGateway\ModbusGateway.exe" start= auto
   ```
2. **設定服務異常崩潰自動重啟**（發生錯誤 5 秒後自動恢復）：
   ```cmd
   sc failure "IndustrialModbusGatewayService" reset= 86400 actions= restart/5000/restart/5000/restart/5000
   ```
3. **啟動服務與確認防火牆**：
   ```cmd
   sc start "IndustrialModbusGatewayService"
   ```
   *(若 SCADA 位於其他電腦，請務必於 Windows Defender 防火牆新增允許 **TCP Port 502 連入** 之規則。)*

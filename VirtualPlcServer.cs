using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NModbus;
using NModbus.Data;

public class VirtualPlcServer
{
    private readonly int _port;
    private readonly byte _slaveId;
    private readonly object _storeLock = new();
    private bool _isInternalUpdate = false;

    private TcpListener _tcpListener;
    private IModbusSlaveNetwork _slaveNetwork;
    private DefaultSlaveDataStore _dataStore;
    private CancellationTokenSource _cts;

    // 外部寫入事件：(0-based 虛擬位址, 寫入的數值/狀態)
    public event Func<ushort, ushort, Task> OnExternalRegisterWritten;
    public event Func<ushort, bool, Task> OnExternalCoilWritten;

    public VirtualPlcServer(int port = 502, byte slaveId = 1)
    {
        _port = port;
        _slaveId = slaveId;
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();

        _tcpListener = new TcpListener(IPAddress.Any, _port);
        _tcpListener.Start();

        var factory = new ModbusFactory();
        _slaveNetwork = factory.CreateSlaveNetwork(_tcpListener);
        _dataStore = new DefaultSlaveDataStore();

        // 1. 監聽保持暫存器 (Holding Registers) 被外部寫入
        if (_dataStore.HoldingRegisters is PointSource<ushort> holdingRegSource)
        {
            holdingRegSource.AfterWrite += (sender, e) =>
            {
                if (_isInternalUpdate) return;

                // 使用 NModbus 標準屬性：e.StartAddress 與 e.NumberOfPoints
                ushort[] values = _dataStore.HoldingRegisters.ReadPoints(e.StartAddress, e.NumberOfPoints);
                for (int i = 0; i < values.Length; i++)
                {
                    ushort zeroBasedAddr = (ushort)(e.StartAddress - 1 + i);
                    OnExternalRegisterWritten?.Invoke(zeroBasedAddr, values[i]);
                }
            };
        }

        // 2. 監聽線圈 (Coils) 被外部寫入
        if (_dataStore.CoilDiscretes is PointSource<bool> coilSource)
        {
            coilSource.AfterWrite += (sender, e) =>
            {
                if (_isInternalUpdate) return;

                bool[] values = _dataStore.CoilDiscretes.ReadPoints(e.StartAddress, e.NumberOfPoints);
                for (int i = 0; i < values.Length; i++)
                {
                    ushort zeroBasedAddr = (ushort)(e.StartAddress - 1 + i);
                    OnExternalCoilWritten?.Invoke(zeroBasedAddr, values[i]);
                }
            };
        }

        IModbusSlave slave = factory.CreateSlave(_slaveId, _dataStore);
        _slaveNetwork.AddSlave(slave);

        Task.Run(() => _slaveNetwork.ListenAsync(_cts.Token), _cts.Token);

        Console.WriteLine($"[虛擬 PLC] Modbus TCP Server 已啟動，監聽 Port: {_port}, Slave ID: {_slaveId}");
    }

    /// <summary>
    /// 內部更新保持暫存器 (供背景採集迴圈呼叫，不會觸發外部寫入事件)
    /// </summary>
    public void UpdateHoldingRegister(ushort address, ushort value)
    {
        lock (_storeLock)
        {
            _isInternalUpdate = true;
            try
            {
                _dataStore.HoldingRegisters.WritePoints((ushort)(address + 1), new ushort[] { value });
            }
            finally
            {
                _isInternalUpdate = false;
            }
        }
    }

    /// <summary>
    /// 內部更新 32-bit 浮點數至連續兩個保持暫存器 (標準 ABCD 格式)
    /// </summary>
    public void UpdateHoldingRegisterFloat32(ushort startAddress, float floatValue)
    {
        byte[] bytes = BitConverter.GetBytes(floatValue);
        ushort reg0 = (ushort)((bytes[3] << 8) | bytes[2]);
        ushort reg1 = (ushort)((bytes[1] << 8) | bytes[0]);

        lock (_storeLock)
        {
            _isInternalUpdate = true;
            try
            {
                _dataStore.HoldingRegisters.WritePoints((ushort)(startAddress + 1), new ushort[] { reg0, reg1 });
            }
            finally
            {
                _isInternalUpdate = false;
            }
        }
    }

    /// <summary>
    /// 內部更新線圈狀態
    /// </summary>
    public void UpdateCoil(ushort address, bool state)
    {
        lock (_storeLock)
        {
            _isInternalUpdate = true;
            try
            {
                _dataStore.CoilDiscretes.WritePoints((ushort)(address + 1), new bool[] { state });
            }
            finally
            {
                _isInternalUpdate = false;
            }
        }
    }

    public ushort ReadHoldingRegister(ushort address)
    {
        return _dataStore.HoldingRegisters.ReadPoints((ushort)(address + 1), 1)[0];
    }

    public void Stop()
    {
        _cts?.Cancel();
        _tcpListener?.Stop();
        Console.WriteLine("[虛擬 PLC] 伺服器已停止。");
    }
}

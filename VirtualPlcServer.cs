using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NModbus;
using NModbus.Data;
using Serilog;

public class VirtualPlcServer
{
    private readonly int _port;
    private readonly byte _slaveId;
    private readonly object _storeLock = new();
    private bool _isInternalUpdate = false;

    private TcpListener _tcpListener;
    private IModbusSlaveNetwork _slaveNetwork;

    private PointSource<ushort> _holdingRegisters;
    private PointSource<bool> _coilDiscretes;
    private CancellationTokenSource _cts;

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

        // 1. 建立我們自己的 PointSource 實例
        _holdingRegisters = new PointSource<ushort>();
        _coilDiscretes = new PointSource<bool>();

        // 2. 直接綁定 AfterWrite 事件
        _holdingRegisters.AfterWrite += (sender, e) =>
        {
            Log.Information($"[偵測外部寫入] StartAddress={e.StartAddress}, Count={e.NumberOfPoints}, IsInternal={_isInternalUpdate}");

            if (_isInternalUpdate) return;

            ushort[] values = _holdingRegisters.ReadPoints(e.StartAddress, e.NumberOfPoints);
            for (int i = 0; i < values.Length; i++)
            {
                ushort zeroBasedAddr = (ushort)(e.StartAddress - 1 + i);
                OnExternalRegisterWritten?.Invoke(zeroBasedAddr, values[i]);
            }
        };

        _coilDiscretes.AfterWrite += (sender, e) =>
        {
            if (_isInternalUpdate) return;

            bool[] values = _coilDiscretes.ReadPoints(e.StartAddress, e.NumberOfPoints);
            for (int i = 0; i < values.Length; i++)
            {
                ushort zeroBasedAddr = (ushort)(e.StartAddress - 1 + i);
                OnExternalCoilWritten?.Invoke(zeroBasedAddr, values[i]);
            }
        };

        // 3. 使用自訂的 CustomSlaveDataStore 傳入建構子，完全避開唯讀屬性錯誤
        var dataStore = new CustomSlaveDataStore(_holdingRegisters, _coilDiscretes);

        IModbusSlave slave = factory.CreateSlave(_slaveId, dataStore);
        _slaveNetwork.AddSlave(slave);

        Task.Run(() => _slaveNetwork.ListenAsync(_cts.Token), _cts.Token);

        Log.Information($"[虛擬 PLC] Modbus TCP Server 已啟動，監聽 Port: {_port}, Slave ID: {_slaveId}");
    }

    public void UpdateHoldingRegister(ushort address, ushort value)
    {
        lock (_storeLock)
        {
            _isInternalUpdate = true;
            try
            {
                _holdingRegisters.WritePoints((ushort)(address + 1), new ushort[] { value });
            }
            finally
            {
                _isInternalUpdate = false;
            }
        }
    }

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
                _holdingRegisters.WritePoints((ushort)(startAddress + 1), new ushort[] { reg0, reg1 });
            }
            finally
            {
                _isInternalUpdate = false;
            }
        }
    }

    public void UpdateCoil(ushort address, bool state)
    {
        lock (_storeLock)
        {
            _isInternalUpdate = true;
            try
            {
                _coilDiscretes.WritePoints((ushort)(address + 1), new bool[] { state });
            }
            finally
            {
                _isInternalUpdate = false;
            }
        }
    }

    public ushort ReadHoldingRegister(ushort address)
    {
        return _holdingRegisters.ReadPoints((ushort)(address + 1), 1)[0];
    }

    public void Stop()
    {
        _cts?.Cancel();
        _tcpListener?.Stop();
        Log.Information("[虛擬 PLC] 伺服器已停止。");
    }
}

/// <summary>
/// 自訂 ISlaveDataStore 實作，允許直接注入我們掌控的 PointSource 實例
/// </summary>
public class CustomSlaveDataStore : ISlaveDataStore
{
    public IPointSource<ushort> HoldingRegisters { get; }
    public IPointSource<ushort> InputRegisters { get; } = new PointSource<ushort>();
    public IPointSource<bool> CoilDiscretes { get; }
    public IPointSource<bool> CoilInputs { get; } = new PointSource<bool>();

    public CustomSlaveDataStore(PointSource<ushort> holdingRegisters, PointSource<bool> coilDiscretes)
    {
        HoldingRegisters = holdingRegisters;
        CoilDiscretes = coilDiscretes;
    }
}

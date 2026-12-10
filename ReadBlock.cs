using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NModbus;

namespace Modbus
{
    /// <summary>
    /// 代表一個合併後的連續讀取區塊
    /// </summary>
    public class ReadBlock
    {
        public string RegisterType { get; set; } = string.Empty; // "HoldingRegister", "InputRegister", "Coil", "DiscreteInput"
        public ushort StartAddress { get; set; } = 0;
        public ushort Count { get; set; } = 0; // 16-bit 佔 1 個長度，32-bit 佔 2 個長度
        public List<TagItemWithAddress> Tags { get; set; } = new();
    }

    public class TagItemWithAddress
    {
        public TagConfig? Config { get; set; }
        public ushort ProtocolAddress { get; set; }
        public ushort Length { get; set; } // 16-bit 佔 1 個長度，32-bit 佔 2 個長度
    }

    public static class ModbusBlockOptimizer
    {
        /// <summary>
        /// 將單台 PLC 的所有點位自動合併為最佳化的讀取區塊
        /// </summary>
        public static List<ReadBlock> BuildOptimizedBlocks(
            DeviceConfig device,
            ushort maxRegisterBlockSize = 120,
            ushort maxRegisterGap = 15,
            ushort maxCoilBlockSize = 1000,
            ushort maxCoilGap = 64)
        {
            var allBlocks = new List<ReadBlock>();

            // 1. 預先計算每個 Tag 的實際協定起始位址與佔用長度
            var mappedTags = device.Tags.Select(t => new TagItemWithAddress
            {
                Config = t,
                ProtocolAddress = ModbusDataConverter.GetProtocolAddress(t, device.ProtocolSettings),
                Length = GetTagWordLength(t.DataType)
            }).ToList();

            // 2. 依照 RegisterType 分組並各自進行位址排序與合併
            var groupedByType = mappedTags.GroupBy(x => x.Config.RegisterType);

            foreach (var group in groupedByType)
            {
                string regType = group.Key;
                bool isCoilType = regType is "Coil" or "DiscreteInput";

                ushort maxSize = isCoilType ? maxCoilBlockSize : maxRegisterBlockSize;
                ushort maxGap = isCoilType ? maxCoilGap : maxRegisterGap;

                // 依照起始位址由小到大排序 (Greedy 演算法前置步驟)
                var sortedTags = group.OrderBy(x => x.ProtocolAddress).ToList();

                ReadBlock? currentBlock = null;

                foreach (var tag in sortedTags)
                {
                    if (currentBlock == null)
                    {
                        currentBlock = CreateNewBlock(regType, tag);
                        continue;
                    }

                    int currentEnd = currentBlock.StartAddress + currentBlock.Count;
                    int tagEnd = tag.ProtocolAddress + tag.Length;

                    // 計算新點位與目前區塊尾端的空洞距離 (若重疊則為負數或 0)
                    int gap = tag.ProtocolAddress - currentEnd;
                    // 計算合併後的總長度
                    int newTotalCount = Math.Max(currentEnd, tagEnd) - currentBlock.StartAddress;

                    // 判斷是否滿足合併條件：空洞在允許範圍內，且總長度未超過協定上限
                    if (gap <= maxGap && newTotalCount <= maxSize)
                    {
                        currentBlock.Count = (ushort)newTotalCount;
                        currentBlock.Tags.Add(tag);
                    }
                    else
                    {
                        // 超過限制，封存目前區塊並開啟下一個新區塊
                        allBlocks.Add(currentBlock);
                        currentBlock = CreateNewBlock(regType, tag);
                    }
                }

                if (currentBlock != null)
                {
                    allBlocks.Add(currentBlock);
                }
            }

            return allBlocks;
        }

        private static ReadBlock CreateNewBlock(string regType, TagItemWithAddress firstTag)
        {
            return new ReadBlock
            {
                RegisterType = regType,
                StartAddress = firstTag.ProtocolAddress,
                Count = firstTag.Length,
                Tags = new List<TagItemWithAddress> { firstTag }
            };
        }

        private static ushort GetTagWordLength(string dataType)
        {
            return dataType is "Int32" or "UInt32" or "Float32" ? (ushort)2 : (ushort)1;
        }
        public static async Task PollDeviceWithBlocksAsync(
        IModbusMaster master,
        DeviceConfig device,
        List<ReadBlock> blocks)
        {
            foreach (var block in blocks)
            {
                if (block.RegisterType == "HoldingRegister")
                {
                    // 一次抓取整個連續區塊的暫存器
                    ushort[] rawBlockData = await master.ReadHoldingRegistersAsync(
                        device.SlaveId, block.StartAddress, block.Count);

                    foreach (var tagItem in block.Tags)
                    {
                        // 計算該點位在整個區塊陣列中的相對索引位置
                        int relativeIndex = tagItem.ProtocolAddress - block.StartAddress;

                        // 取出該點位所需的 1 或 2 個暫存器進行解析
                        ushort[] slice = new ushort[tagItem.Length];
                        Array.Copy(rawBlockData, relativeIndex, slice, 0, tagItem.Length);

                        object finalValue = ModbusDataConverter.ParseRegisters(
                            slice, tagItem.Config, device.ProtocolSettings.ByteOrder);

                        Console.WriteLine($"[{tagItem.Config.TagName}] = {finalValue}");
                    }
                }
                else if (block.RegisterType == "Coil")
                {
                    // 一次抓取整個連續區塊的線圈
                    bool[] rawCoilData = await master.ReadCoilsAsync(
                        device.SlaveId, block.StartAddress, block.Count);

                    foreach (var tagItem in block.Tags)
                    {
                        int relativeIndex = tagItem.ProtocolAddress - block.StartAddress;
                        bool state = rawCoilData[relativeIndex];

                        Console.WriteLine($"[{tagItem.Config.TagName}] = {state}");
                    }
                }
            }
        }
    }
}

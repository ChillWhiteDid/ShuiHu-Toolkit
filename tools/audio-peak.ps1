<#
  audio-peak.ps1 - 采样「本机默认输出设备上各音频会话的峰值」，用来确认游戏是否真的在出声

  用途：InMM 换 Player 后端后，肉眼听不到；看哪个进程的音频会话 peak > 0 即可证明在播。
  用法：powershell -NoProfile -ExecutionPolicy Bypass -File tools\audio-peak.ps1 [-Sec 8] [-IntervalMs 200]
#>
[CmdletBinding()]
param([int]$Sec = 8, [int]$IntervalMs = 200)
$ErrorActionPreference = 'Stop'

$code = @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class AudioPeak
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        int NotImpl1();
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        int NotImpl2();
        int NotImpl3();
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        int NotImpl1();
        int NotImpl2();
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        int NotImpl1();
        int NotImpl2();
        int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        int NotImpl3();
        int NotImpl4();
        int NotImpl5();
        int NotImpl6();
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        int GetCount(out int SessionCount);
        int GetSession(int SessionCount, out IAudioSessionControl Session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl
    {
        int GetState(out int pRetVal);
        int NotImpl1();
        int NotImpl2();
        int NotImpl3();
        int NotImpl4();
        int NotImpl5();
        int NotImpl6();
        int NotImpl7();
        int NotImpl8();
    }

    [ComImport, Guid("BF448BEF-B4D0-4CF0-9A9B-6B1F6B4E1B4B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        int GetState(out int pRetVal);
        int NotImpl1();
        int NotImpl2();
        int NotImpl3();
        int NotImpl4();
        int NotImpl5();
        int NotImpl6();
        int NotImpl7();
        int NotImpl8();
        int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int GetProcessId(out int pRetVal);
        int IsSystemSoundsSession();
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        int GetPeakValue(out float pfPeak);
        int NotImpl1();
        int NotImpl2();
        int NotImpl3();
    }

    const int eRender = 0, eConsole = 0, CLSCTX_ALL = 23;

    public class Sample
    {
        public int Pid;
        public int State;
        public float Peak;
        public string Name = "?";
        public string Ident = "";
    }

    static IMMDevice GetDefaultDevice()
    {
        var enumObj = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
        IMMDevice dev;
        int hr = enumObj.GetDefaultAudioEndpoint(eRender, eConsole, out dev);
        if (hr != 0) throw new COMException("GetDefaultAudioEndpoint failed", hr);
        return dev;
    }

    public static List<Sample> Enumerate()
    {
        var result = new List<Sample>();
        IMMDevice dev = GetDefaultDevice();
        Guid iidSm2 = typeof(IAudioSessionManager2).GUID;
        object sm2obj;
        int hr = dev.Activate(ref iidSm2, CLSCTX_ALL, IntPtr.Zero, out sm2obj);
        if (hr != 0) throw new COMException("Activate(IAudioSessionManager2) failed", hr);
        var sm2 = (IAudioSessionManager2)sm2obj;
        IAudioSessionEnumerator enumerator;
        hr = sm2.GetSessionEnumerator(out enumerator);
        if (hr != 0) throw new COMException("GetSessionEnumerator failed", hr);
        int count;
        enumerator.GetCount(out count);
        for (int i = 0; i < count; i++)
        {
            IAudioSessionControl ctrl;
            if (enumerator.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
            var s = new Sample();
            ctrl.GetState(out s.State);
            var c2 = ctrl as IAudioSessionControl2;
            if (c2 != null)
            {
                int pid; if (c2.GetProcessId(out pid) == 0) s.Pid = pid;
                string id; if (c2.GetSessionIdentifier(out id) == 0) s.Ident = id;
            }
            Guid iidMeter = typeof(IAudioMeterInformation).GUID;
            try
            {
                object devObj;
                if (dev.Activate(ref iidMeter, CLSCTX_ALL, IntPtr.Zero, out devObj) == 0)
                {
                    // 设备级 peak 只能作为整体参考；会话级 peak 需要 IAudioSessionControl2 的 QI，
                    // 简化处理：这里先取设备级 peak（同一时刻只有一个声源时足以判断有没有声音）
                    var meter = (IAudioMeterInformation)devObj;
                    float pk; meter.GetPeakValue(out pk); s.Peak = pk;
                }
            }
            catch { }
            try { if (s.Pid > 0) s.Name = System.Diagnostics.Process.GetProcessById(s.Pid).ProcessName; } catch { s.Name = "(pid " + s.Pid + ")"; }
            result.Add(s);
        }
        return result;
    }
}
'@
if (-not ('AudioPeak' -as [type])) { Add-Type -TypeDefinition $code -Language CSharp }

Write-Host ("采样 {0}s，间隔 {1}ms；只打印「设备峰值>0.5%」的采样与全部会话列表" -f $Sec, $IntervalMs)
$peakMax = 0.0; $lastSessions = $null; $maxSessions = $null
$sw = [Diagnostics.Stopwatch]::StartNew()
while ($sw.Elapsed.TotalSeconds -lt $Sec) {
    try {
        $sessions = [AudioPeak]::Enumerate()
        $lastSessions = $sessions
        $p = ($sessions | Measure-Object -Property Peak -Maximum).Maximum
        if ($p -gt $peakMax) { $peakMax = $p; $maxSessions = $sessions }
    } catch { Write-Host ("采样失败: " + $_.Exception.Message); break }
    Start-Sleep -Milliseconds $IntervalMs
}
Write-Host ("设备峰值 max = {0:P2}" -f $peakMax)
if ($lastSessions) {
    Write-Host '--- 最后一次采样会话 ---'
    $lastSessions | Select-Object Pid, Name, State, @{n='Peak';e={'{0:P2}' -f $_.Peak}}, Ident | Format-Table -AutoSize
}
if ($maxSessions -and $peakMax -gt 0.005) {
    Write-Host '--- 峰值时刻会话 ---'
    $maxSessions | Select-Object Pid, Name, State, @{n='Peak';e={'{0:P2}' -f $_.Peak}}, Ident | Format-Table -AutoSize
}
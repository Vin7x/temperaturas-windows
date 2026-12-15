using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;

namespace Temperaturas
{
    [Flags]
    public enum Device { Cpu = 1, Gpu = 2, Memory = 4, Board = 8, All = 15 }

    [Serializable]
    public sealed class Reading
    {
        public Device Device;
        public string Hardware;
        public string Sensor;
        public float Celsius;
    }

    internal static class EngineFiles
    {
        public const string Release = "https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/tag/v0.9.6";
        private const string Archive = "https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/download/v0.9.6/LibreHardwareMonitor.zip";
        private const string Sha256 = "086d9f1b5a99e643edc2cfaaac16051685b551e4c5ac0b32a57c58c0e529c001";
        public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PainelTemperaturas");
        private const string Library = "LibreHardwareMonitorLib.dll";
        private static readonly string Engine = Path.Combine(Data, "LibreHardwareMonitor-0.9.6");
        private static readonly string Bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LibreHardwareMonitor");

        public static string InstalledLibrary
        {
            get
            {
                string local = Path.Combine(Engine, Library);
                return File.Exists(local) ? local : Path.Combine(Bundled, Library);
            }
        }

        public static void Install(string localZip)
        {
            Directory.CreateDirectory(Data);
            string staging = Path.Combine(Data, Guid.NewGuid().ToString("N"));
            string zip = staging + ".zip";
            try
            {
                if (localZip == null)
                {
                    using (var client = new DownloadClient())
                        client.DownloadFile(Archive, zip);
                }
                else
                {
                    File.Copy(localZip, zip);
                }

                using (var file = File.OpenRead(zip))
                using (var algorithm = SHA256.Create())
                {
                    string hash = BitConverter.ToString(algorithm.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
                    if (hash != Sha256)
                        throw new InvalidDataException("O arquivo precisa ser o LibreHardwareMonitor.zip oficial da versão 0.9.6.");
                }

                ZipFile.ExtractToDirectory(zip, staging);
                string assembly = Directory.GetFiles(staging, Library, SearchOption.AllDirectories).Single();
                if (Directory.Exists(Engine))
                    Directory.Delete(Engine, true);
                Directory.Move(Path.GetDirectoryName(assembly), Engine);
            }
            finally
            {
                if (File.Exists(zip)) File.Delete(zip);
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
        }

        private sealed class DownloadClient : WebClient
        {
            protected override WebRequest GetWebRequest(Uri address)
            {
                var request = (HttpWebRequest)base.GetWebRequest(address);
                request.Timeout = 20000;
                request.ReadWriteTimeout = 20000;
                return request;
            }
        }
    }

    internal sealed class Monitor : IDisposable
    {
        private AppDomain domain;
        private LibraryMonitor library;

        public List<Reading> Read(Device devices)
        {
            if (library == null)
            {
                string path = Path.GetDirectoryName(EngineFiles.InstalledLibrary);
                domain = AppDomain.CreateDomain("Libre Hardware Monitor", null, new AppDomainSetup
                {
                    ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                    ConfigurationFile = Path.Combine(path, "LibreHardwareMonitor.exe.config")
                });
                try
                {
                    Type bridge = typeof(LibraryMonitor);
                    library = (LibraryMonitor)domain.CreateInstanceFromAndUnwrap(bridge.Assembly.Location, bridge.FullName);
                    library.LibraryPath = EngineFiles.InstalledLibrary;
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }
            return library.Read(devices);
        }

        public void Dispose()
        {
            if (domain == null) return;
            try
            {
                if (library != null) library.Dispose();
            }
            finally
            {
                AppDomain.Unload(domain);
                library = null;
                domain = null;
            }
        }
    }

    public sealed class LibraryMonitor : MarshalByRefObject, IDisposable
    {
        private object computer;
        private Type computerType;
        private Type hardwareType;
        private Type sensorType;
        private Device enabled;
        public string LibraryPath { private get; set; }

        public override object InitializeLifetimeService() { return null; }

        public List<Reading> Read(Device devices)
        {
            if (devices == 0) return new List<Reading>();
            if (computer == null || enabled != devices)
            {
                Dispose();
                Open(devices);
            }

            var readings = new List<Reading>();
            foreach (object hardware in (IEnumerable)computerType.GetProperty("Hardware").GetValue(computer, null))
            {
                string type = Get(hardwareType, hardware, "HardwareType").ToString();
                Device device = Category(type);
                if ((devices & device) == 0) continue;
                string name = (string)Get(hardwareType, hardware, "Name");
                var available = new List<Reading>();
                ReadHardware(hardware, device, name, available);
                Reading chosen = Choose(available);
                if (chosen != null) readings.Add(chosen);
            }
            return readings;
        }

        private void Open(Device devices)
        {
            Assembly library = Assembly.LoadFrom(LibraryPath);
            computerType = library.GetType("LibreHardwareMonitor.Hardware.Computer", true);
            hardwareType = library.GetType("LibreHardwareMonitor.Hardware.IHardware", true);
            sensorType = library.GetType("LibreHardwareMonitor.Hardware.ISensor", true);
            computer = Activator.CreateInstance(computerType);
            try
            {
                Enable("IsCpuEnabled", Device.Cpu, devices);
                Enable("IsGpuEnabled", Device.Gpu, devices);
                Enable("IsMemoryEnabled", Device.Memory, devices);
                Enable("IsMotherboardEnabled", Device.Board, devices);
                computerType.GetMethod("Open").Invoke(computer, null);
                enabled = devices;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void Enable(string property, Device device, Device devices)
        {
            computerType.GetProperty(property).SetValue(computer, (devices & device) != 0, null);
        }

        private void ReadHardware(object hardware, Device device, string name, List<Reading> readings)
        {
            try
            {
                hardwareType.GetMethod("Update").Invoke(hardware, null);
                foreach (object sensor in (IEnumerable)Get(hardwareType, hardware, "Sensors"))
                {
                    if (Get(sensorType, sensor, "SensorType").ToString() != "Temperature") continue;
                    if ((bool)Get(sensorType, sensor, "IsDefaultHidden")) continue;
                    string sensorName = (string)Get(sensorType, sensor, "Name");
                    if (sensorName.IndexOf("distance", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        sensorName.IndexOf("tjmax", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    object value = Get(sensorType, sensor, "Value");
                    if (value == null) continue;
                    float celsius = Convert.ToSingle(value, CultureInfo.InvariantCulture);
                    if (float.IsNaN(celsius) || celsius < -100 || celsius > 200) continue;
                    readings.Add(new Reading
                    {
                        Device = device,
                        Hardware = name,
                        Sensor = sensorName,
                        Celsius = celsius
                    });
                }
            }
            catch (TargetInvocationException)
            {
                // An unreadable sensor chip should not prevent updates from other hardware.
            }

            foreach (object child in (IEnumerable)Get(hardwareType, hardware, "SubHardware"))
                ReadHardware(child, device, name, readings);
        }

        private static object Get(Type type, object instance, string property)
        {
            return type.GetProperty(property).GetValue(instance, null);
        }

        internal static Device Category(string hardware)
        {
            if (hardware == "Cpu") return Device.Cpu;
            if (hardware.StartsWith("Gpu", StringComparison.Ordinal)) return Device.Gpu;
            if (hardware == "Memory") return Device.Memory;
            if (hardware == "Motherboard") return Device.Board;
            return 0;
        }

        internal static Reading Choose(IEnumerable<Reading> readings)
        {
            return readings.OrderBy(Rank).ThenByDescending(reading => reading.Celsius).FirstOrDefault();
        }

        private static int Rank(Reading reading)
        {
            string name = reading.Sensor.Trim().ToLowerInvariant();
            switch (reading.Device)
            {
                case Device.Cpu:
                    if (name == "core (tctl/tdie)" || name == "cpu package" || name == "cpu (tctl/tdie)") return 0;
                    if (name.Contains("tdie")) return 1;
                    if (name.Contains("tctl")) return 2;
                    return name.Contains("core") ? 3 : 4;
                case Device.Gpu:
                    if (name == "gpu core" || name == "gpu temperature") return 0;
                    return name.Contains("hot spot") || name.Contains("hotspot") ? 1 : 2;
                case Device.Board:
                    if (name == "motherboard" || name == "system" || name == "mainboard") return 0;
                    if (name.Contains("cpu")) return 3;
                    return name.Contains("aux") || name.StartsWith("temperature #") ? 2 : 1;
                default:
                    return 0;
            }
        }

        public void Dispose()
        {
            if (computer == null) return;
            try { computerType.GetMethod("Close").Invoke(computer, null); }
            catch (TargetInvocationException) { }
            finally { computer = null; }
        }
    }
}

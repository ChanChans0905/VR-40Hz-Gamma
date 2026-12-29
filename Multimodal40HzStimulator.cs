using System;
using System.Collections;
using System.IO;
using System.IO.Ports;
using System.Reflection;
using System.Threading;
using UnityEngine;

[RequireComponent(typeof(Renderer))]
[RequireComponent(typeof(AudioSource))]
public class Multimodal40HzStimulator : MonoBehaviour
{
    [Header("Emotiv Marker")]
    public SimpleExample emotiv;
    public bool enableAutoMarker = true;
    public bool autoFindEmotivIfNull = true;

    [Header("Trial Timing")]
    public int trials;
    public float onSeconds;
    public Vector2 offRangeSeconds;

    [Header("Visual")]
    public Color a = Color.black;
    public Color b = Color.white;
    public Color off = Color.black;

    [Header("Peripheral Masking")]
    public bool enablePeripheralMask = false;
    public GameObject centralMaskObject;

    [Header("Audio")]
    public bool enableAudio = true;
    [Range(0f, 1f)] public float audioVol = 0.25f;
    public float carrierHz = 1000f;
    public float audioLeadSeconds = 0.0f;

    [Header("Haptic Serial")]
    public bool enableArduinoTactile = true;
    public string arduinoPortName = "COM3";
    public int arduinoBaudRate = 500000;
    public float tactileTargetHz = 40.0f;
    public float tactileLeadSeconds = 0.0f;

    [Header("Calibration")]
    public float calibrationSeconds = 15f;

    [Header("Display / XR")]
    public int targetDisplayHz = 80;
    public bool forceRefreshRate = true;
    public bool disableSpaceWarp = true;

    const float HALF = 0.0125f;
    const int FADE_SAMPLES = 128;

    Renderer _r;
    MaterialPropertyBlock _mpb;

    AudioSource _as;
    int _sr, _ch;
    int _samplesPerHalf;
    double _carrierPhaseInc;
    long _sampleCounter = 0;

    readonly object _audioLock = new object();
    double _dspOnStart = 0.0;
    double _dspOnEnd = 0.0;
    volatile int _audioGate = 0;
    float _gateGain = 0f;

    Coroutine _co;

    StreamWriter _unityCsv;
    StreamWriter _arduinoCsv;
    readonly object _csvLock = new object();

    SerialPort _arduinoPort;
    Thread _serialThread;
    volatile bool _serialThreadRunning = false;
    volatile bool _arduinoDataStarted = false;

    void Awake()
    {
        ConfigureDisplayTiming();

        _r = GetComponent<Renderer>();
        _mpb = new MaterialPropertyBlock();

        if (enableAudio)
        {
            _as = GetComponent<AudioSource>();
            _as.playOnAwake = false;
            _as.loop = true;
            _as.spatialBlend = 0f;
            _as.volume = 1f;
            _as.mute = true;

            _sr = AudioSettings.outputSampleRate;
            _ch = (AudioSettings.speakerMode == AudioSpeakerMode.Mono) ? 1 : 2;

            _samplesPerHalf = Mathf.Max(1, Mathf.RoundToInt(HALF * _sr));
            _carrierPhaseInc = 2.0 * Mathf.PI * carrierHz / _sr;

            AudioClip clip = AudioClip.Create("Stim40Hz_Runtime", _sr, _ch, _sr, true, OnPcmRead);
            _as.clip = clip;
            _as.Play();
            _as.mute = false;

            _audioGate = 0;
        }

        SetColor(off);
        SetCentralMaskActive(false);

        InitUnityCsv();
        if (enableArduinoTactile)
        {
            InitArduinoCsv();
            OpenArduinoSerial();
        }
    }

    void OnEnable()
    {
        if (_co == null)
            _co = StartCoroutine(Run());
    }

    void OnDisable()
    {
        Cleanup();
    }

    void OnApplicationQuit()
    {
        Cleanup();
    }

    void Cleanup()
    {
        if (_co != null)
        {
            StopCoroutine(_co);
            _co = null;
        }

        SetColor(off);
        SetCentralMaskActive(false);
        AudioHardOff();
        SendArduinoCommand("STOP");

        CloseArduinoSerial();
        CloseUnityCsv();
        CloseArduinoCsv();
    }

    IEnumerator Run()
    {
        if (autoFindEmotivIfNull && emotiv == null)
            emotiv = FindFirstObjectByType<SimpleExample>();

        if (enableArduinoTactile)
        {
            SetColor(off);
            AudioHardOff();

            SendArduinoCommand("CALIBRATE");
            WriteUnityCsv(10);

            yield return new WaitForSecondsRealtime(calibrationSeconds);

            SendArduinoCommand("STOP");
            WriteUnityCsv(11);

            yield return new WaitForSecondsRealtime(1f);
        }

        for (int t = 0; t < trials; t++)
        {
            float audioLead = Mathf.Max(0f, audioLeadSeconds);
            float tactileLead = Mathf.Max(0f, tactileLeadSeconds);

            float leadMax = Mathf.Max(audioLead, tactileLead);
            float visualStart = Time.unscaledTime + leadMax;
            float audioStart = visualStart - audioLead;
            float tactileStart = visualStart - tactileLead;
            float stimEnd = visualStart + onSeconds;

            bool visualStarted = false;
            bool audioStarted = false;
            bool tactileStarted = false;
            bool vState = false;

            while (Time.unscaledTime < stimEnd)
            {
                float now = Time.unscaledTime;

                if (!audioStarted && enableAudio && now >= audioStart)
                {
                    StartAudioWindowGated(stimEnd - audioStart);
                    audioStarted = true;
                    WriteUnityCsv(3);
                }

                if (!tactileStarted && enableArduinoTactile && now >= tactileStart)
                {
                    SendArduinoCommand($"START,{tactileTargetHz:F2}");
                    tactileStarted = true;
                    WriteUnityCsv(5);
                }

                if (!visualStarted && now >= visualStart)
                {
                    visualStarted = true;
                    WriteUnityCsv(1);
                    TryInjectMarkerOn(t);
                    SetCentralMaskActive(true);
                }

                if (visualStarted)
                {
                    vState = !vState;
                    SetColor(vState ? b : a);
                }

                yield return null;
            }

            if (visualStarted)
            {
                SetColor(off);
                SetCentralMaskActive(false);
                WriteUnityCsv(2);
                TryInjectMarkerOff(t);
            }
            if (audioStarted && enableAudio)
            {
                AudioHardOff();
                WriteUnityCsv(4);
            }
            if (tactileStarted && enableArduinoTactile)
            {
                SendArduinoCommand("STOP");
                WriteUnityCsv(6);
            }

            yield return new WaitForSecondsRealtime(
                UnityEngine.Random.Range(offRangeSeconds.x, offRangeSeconds.y));
        }

        SetColor(off);
        SetCentralMaskActive(false);
        AudioHardOff();
        SendArduinoCommand("STOP");
        _co = null;
    }

    void TryInjectMarkerOn(int trialIndex)
    {
        if (!enableAutoMarker || emotiv == null) return;
        try { emotiv.InjectStimOn(trialIndex); } catch { }
    }

    void TryInjectMarkerOff(int trialIndex)
    {
        if (!enableAutoMarker || emotiv == null) return;
        try { emotiv.InjectStimOff(trialIndex); } catch { }
    }

    void InitUnityCsv()
    {
        if (_unityCsv != null) return;
        string path = Path.Combine(Application.persistentDataPath, $"StimLog_Unity_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        _unityCsv = new StreamWriter(path, append: false);
        _unityCsv.WriteLine("unix_ms,unity_unscaled_time,event_code");
        _unityCsv.Flush();
    }

    void WriteUnityCsv(int code)
    {
        if (_unityCsv == null) return;
        long unixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _unityCsv.WriteLine($"{unixMs},{Time.unscaledTime:F6},{code}");
        _unityCsv.Flush();
    }

    void CloseUnityCsv()
    {
        if (_unityCsv == null) return;
        _unityCsv.Flush();
        _unityCsv.Close();
        _unityCsv = null;
    }

    void InitArduinoCsv()
    {
        if (_arduinoCsv != null) return;
        string path = Path.Combine(Application.persistentDataPath, $"StimLog_Arduino_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        _arduinoCsv = new StreamWriter(path, append: false);
        _arduinoCsv.WriteLine("receive_unix_ms,time_us,stim,pwm,hz,x,y,z,cds,mic");
        _arduinoCsv.Flush();
    }

    void CloseArduinoCsv()
    {
        if (_arduinoCsv == null) return;
        lock (_csvLock)
        {
            _arduinoCsv.Flush();
            _arduinoCsv.Close();
            _arduinoCsv = null;
        }
    }

    void OpenArduinoSerial()
    {
        try
        {
            _arduinoPort = new SerialPort(arduinoPortName, arduinoBaudRate, Parity.None, 8, StopBits.One);
            _arduinoPort.NewLine = "\n";
            _arduinoPort.ReadTimeout = 100;
            _arduinoPort.WriteTimeout = 100;
            _arduinoPort.DtrEnable = true;
            _arduinoPort.RtsEnable = true;
            _arduinoPort.Open();

            Thread.Sleep(2000);

            _arduinoPort.DiscardInBuffer();
            _arduinoPort.DiscardOutBuffer();

            _arduinoDataStarted = false;
            _serialThreadRunning = true;
            _serialThread = new Thread(ArduinoReaderLoop) { IsBackground = true };
            _serialThread.Start();

            SendArduinoCommand("INIT");
        }
        catch (Exception e)
        {
            Debug.LogError("[Multimodal40Hz] " + e.Message);
        }
    }

    void CloseArduinoSerial()
    {
        _serialThreadRunning = false;
        try { _serialThread?.Join(500); } catch { }
        try { if (_arduinoPort?.IsOpen == true) _arduinoPort.Close(); } catch { }
        _serialThread = null;
        _arduinoPort = null;
        _arduinoDataStarted = false;
    }

    void ArduinoReaderLoop()
    {
        while (_serialThreadRunning)
        {
            try
            {
                if (_arduinoPort == null || !_arduinoPort.IsOpen)
                {
                    Thread.Sleep(10);
                    continue;
                }

                string line = _arduinoPort.ReadLine();
                if (string.IsNullOrWhiteSpace(line)) continue;

                string trimmed = line.Trim();

                if (trimmed == "LOG_START")
                {
                    _arduinoDataStarted = true;
                    continue;
                }
                if (trimmed == "CALIBRATE_START" || trimmed == "CALIBRATE_DONE" ||
                    trimmed.StartsWith("CALIB_STABLE:") || trimmed.StartsWith("time_us,"))
                {
                    continue;
                }
                if (!_arduinoDataStarted) continue;

                long unixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                lock (_csvLock)
                {
                    if (_arduinoCsv != null)
                    {
                        _arduinoCsv.WriteLine($"{unixMs},{trimmed}");
                        _arduinoCsv.Flush();
                    }
                }
            }
            catch (TimeoutException) { }
            catch { Thread.Sleep(10); }
        }
    }

    void SendArduinoCommand(string cmd)
    {
        if (!enableArduinoTactile) return;
        if (_arduinoPort == null || !_arduinoPort.IsOpen) return;
        try { _arduinoPort.WriteLine(cmd); } catch { }
    }

    void ConfigureDisplayTiming()
    {
        if (forceRefreshRate)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = targetDisplayHz;
            TrySetOVRSystemDisplayFrequency((float)targetDisplayHz);
        }

        if (disableSpaceWarp)
            TryDisableSpaceWarp();
    }

    void TrySetOVRSystemDisplayFrequency(float hz)
    {
        try
        {
            Type ovrPluginType = FindTypeByName("OVRPlugin");
            if (ovrPluginType == null) return;

            PropertyInfo prop = ovrPluginType.GetProperty("systemDisplayFrequency", BindingFlags.Public | BindingFlags.Static);
            if (prop != null && prop.CanWrite)
            {
                object value = Convert.ChangeType(hz, prop.PropertyType);
                prop.SetValue(null, value, null);
            }
        }
        catch { }
    }

    void TryDisableSpaceWarp()
    {
        try { OVRManager.SetSpaceWarp(false); } catch { }

        try
        {
            Type metaSw = FindTypeByName("MetaXRSpaceWarp");
            if (metaSw != null)
            {
                MethodInfo mi = metaSw.GetMethod("SetSpaceWarp", BindingFlags.Public | BindingFlags.Static);
                if (mi != null)
                    mi.Invoke(null, new object[] { false });
            }
        }
        catch { }
    }

    Type FindTypeByName(string typeName)
    {
        Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
        for (int i = 0; i < assemblies.Length; i++)
        {
            Type t = assemblies[i].GetType(typeName);
            if (t != null) return t;

            Type[] types;
            try { types = assemblies[i].GetTypes(); }
            catch { continue; }

            for (int j = 0; j < types.Length; j++)
            {
                if (types[j].Name == typeName) return types[j];
            }
        }
        return null;
    }

    void SetCentralMaskActive(bool active)
    {
        if (!enablePeripheralMask || centralMaskObject == null) return;
        if (centralMaskObject.activeSelf == active) return;
        centralMaskObject.SetActive(active);
    }

    void SetColor(Color c)
    {
        if (_r == null || _mpb == null) return;
        _r.GetPropertyBlock(_mpb);
        _mpb.SetColor("_BaseColor", c);
        _mpb.SetColor("_Color", c);
        _r.SetPropertyBlock(_mpb);
    }

    void StartAudioWindowGated(float seconds)
    {
        if (!enableAudio || _as == null) return;
        double nowDsp = AudioSettings.dspTime;
        lock (_audioLock)
        {
            _dspOnStart = nowDsp;
            _dspOnEnd = nowDsp + seconds;
        }
        Interlocked.Exchange(ref _sampleCounter, 0);
        _gateGain = 0f;
        _audioGate = 1;
        _as.mute = false;
        _as.Play();
    }

    void AudioHardOff()
    {
        _audioGate = 0;
        _gateGain = 0f;
        Interlocked.Exchange(ref _sampleCounter, 0);
        if (_as != null)
        {
            _as.mute = true;
            _as.Stop();
            if (_as.clip != null) _as.timeSamples = 0;
        }
    }

    void OnPcmRead(float[] data)
    {
        int frames = data.Length / _ch;
        double dsp0 = AudioSettings.dspTime;

        if (!enableAudio || _audioGate == 0)
        {
            Array.Clear(data, 0, data.Length);
            return;
        }

        double onStart, onEnd;
        lock (_audioLock)
        {
            onStart = _dspOnStart;
            onEnd = _dspOnEnd;
        }

        long baseFrame = Interlocked.Read(ref _sampleCounter);

        for (int f = 0; f < frames; f++)
        {
            double t = dsp0 + (double)f / _sr;
            bool inWindow = (t >= onStart) && (t < onEnd);

            _gateGain = Mathf.MoveTowards(_gateGain, inWindow ? 1f : 0f, 1f / FADE_SAMPLES);

            float s = 0f;
            if (_gateGain > 0.0001f && inWindow)
            {
                long n = baseFrame + f;
                int phase = (int)((n / _samplesPerHalf) & 1);
                float ampGate = (phase == 0) ? 0f : 1f;
                float carrier = Mathf.Sin((float)(n * _carrierPhaseInc));
                s = carrier * ampGate * audioVol * _gateGain;
            }

            int idx = f * _ch;
            for (int ch = 0; ch < _ch; ch++) data[idx + ch] = s;
        }

        Interlocked.Add(ref _sampleCounter, frames);
    }
}

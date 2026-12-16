using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace MRUKSpectator.Network
{
    /// <summary>
    /// Low-latency bidirectional LAN voice chat over UDP port 9052 using 16 kHz mono G.711 u-law
    /// (also decodes MVP2 16-bit PCM if received).
    /// Downmixes multi-channel mics and resamples native Windows/Android capture rates to 16 kHz,
    /// with jitter pre-buffering and linear interpolation on playback.
    /// Starts muted by default to avoid same-room acoustic feedback; supports toggle mute or Push-to-Talk.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public class SpectatorVoiceChat : MonoBehaviour
    {
        public static SpectatorVoiceChat Instance { get; private set; }

        public const int DefaultVoicePort = 9052;
        private const int MicSampleRate = 16000;
        private const int FrameSamples = 320; // 20 ms at 16 kHz
        private const int HeaderSize = 4;
        private const int MaxChunkFrames = 1024;
        private const int RingCapacity = 16000;       // 1.0 s buffer capacity
        private const int PreBufferSamples = 960;     // 60 ms jitter pre-buffer
        private const int MaxBufferedSamples = 4000;  // 250 ms max latency cap

        [Header("Voice Settings")]
        [SerializeField] private int _voicePort = DefaultVoicePort;
        [SerializeField, Range(0.2f, 3.0f)] private float _playbackGain = 1.25f;

        public bool IsMuted { get; private set; } = true;
        public bool IsPushToTalkHeld { get; private set; }
        public bool IsTransmitting => (!IsMuted || IsPushToTalkHeld) && _micStarted;
        public bool IsReceivingVoice => (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastReceiveTicks)) < TimeSpan.TicksPerMillisecond * 350;
        public bool HasMicrophone => Microphone.devices != null && Microphone.devices.Length > 0;

        private UdpClient _udp;
        private Thread _recvThread;
        private volatile bool _shouldStop;

        private AudioSource _audioSource;
        private AudioClip _silentClip;
        private AudioClip _micClip;
        private string _micDevice;
        private bool _micStarted;
        private bool _permissionRequested;
        private int _lastMicSamplePos;
        private int _actualMicRate = MicSampleRate;
        private int _actualMicChannels = 1;
        private int _outputSampleRate = 48000;

        // Capture downmix & resampling state
        private float[] _rawCaptureBuffer;
        private readonly float[] _txAccumBuffer = new float[FrameSamples];
        private int _txAccumCount;
        private double _captureResamplePos;
        private float _capturePrevMono;
        private float _captureLpState;
        private bool _captureHasPrev;
        private readonly byte[] _sendPacketBuffer = new byte[HeaderSize + FrameSamples];

        // Per-sender playback jitter buffers & mixing state
        private class SenderStream
        {
            public readonly float[] RingBuffer = new float[RingCapacity];
            public int RingWrite;
            public int RingRead;
            public int RingCount;
            public bool IsPlayingBuffer;
            public float ResamplePhase;
            public float PrevSample;
            public float CurrSample;
            public long LastReceiveTicks;
        }

        private readonly Dictionary<string, SenderStream> _senderStreams = new();
        private readonly List<SenderStream> _senderList = new();
        private readonly object _ringLock = new();

        private long _lastReceiveTicks = long.MinValue / 2;
        private string _lastRemoteIp;
        private readonly object _remoteLock = new();

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;

            _sendPacketBuffer[0] = (byte)'M';
            _sendPacketBuffer[1] = (byte)'V';
            _sendPacketBuffer[2] = (byte)'O';
            _sendPacketBuffer[3] = (byte)'I';

            _outputSampleRate = Mathf.Max(8000, AudioSettings.outputSampleRate);
            _audioSource = GetComponent<AudioSource>();
            if (_audioSource == null) _audioSource = gameObject.AddComponent<AudioSource>();
            _audioSource.playOnAwake = true;
            _audioSource.loop = true;
            _audioSource.spatialBlend = 0f;
            _audioSource.volume = 1f;

            // Silent looping clip ensures Unity invokes OnAudioFilterRead continuously
            _silentClip = AudioClip.Create("VoiceFilterCarrier", _outputSampleRate, 1, _outputSampleRate, false);
            _audioSource.clip = _silentClip;
            _audioSource.Play();

            StartUdpReceiver();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            _shouldStop = true;

            try { _udp?.Close(); } catch { }
            _udp = null;

            StopMic();
            if (_silentClip != null) Destroy(_silentClip);
        }

        public void ToggleMute()
        {
            SetMuted(!IsMuted);
        }

        public void SetMuted(bool muted)
        {
            IsMuted = muted;
            if (!IsMuted)
            {
                EnsureMicStarted();
            }
        }

        public void SetPushToTalk(bool held)
        {
            IsPushToTalkHeld = held;
            if (held)
            {
                EnsureMicStarted();
            }
        }

        private void StartUdpReceiver()
        {
            try
            {
                _udp = new UdpClient();
                _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udp.Client.Bind(new IPEndPoint(IPAddress.Any, _voicePort));

                _shouldStop = false;
                _recvThread = new Thread(ReceiveLoop) { IsBackground = true };
                _recvThread.Start();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SpectatorVoiceChat] Failed to bind UDP port {_voicePort}: {ex.Message}");
            }
        }

        private void ReceiveLoop()
        {
            IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
            while (!_shouldStop && _udp != null)
            {
                try
                {
                    byte[] data = _udp.Receive(ref remote);
                    if (data == null || data.Length <= HeaderSize) continue;

                    bool isPcm16 = data[0] == 'M' && data[1] == 'V' && data[2] == 'P' && data[3] == '2';
                    bool isMuLaw = data[0] == 'M' && data[1] == 'V' && data[2] == 'O' && data[3] == 'I';
                    if (!isPcm16 && !isMuLaw) continue;

                    string rawIp = remote.Address.ToString();
                    string senderIp = rawIp.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) ? rawIp.Substring(7) : rawIp;
                    lock (_remoteLock)
                    {
                        if (senderIp != "127.0.0.1" && senderIp != "::1")
                        {
                            _lastRemoteIp = senderIp;
                        }
                    }

                    int payloadBytes = data.Length - HeaderSize;
                    int sampleCount = isPcm16 ? payloadBytes / 2 : payloadBytes;
                    if (sampleCount <= 0) continue;

                    long nowTicks = DateTime.UtcNow.Ticks;
                    lock (_ringLock)
                    {
                        if (!_senderStreams.TryGetValue(senderIp, out SenderStream stream))
                        {
                            stream = new SenderStream();
                            _senderStreams[senderIp] = stream;
                            _senderList.Add(stream);
                        }

                        for (int i = 0; i < sampleCount; i++)
                        {
                            float s;
                            if (isPcm16)
                            {
                                int off = HeaderSize + i * 2;
                                short pcm = (short)(data[off] | (data[off + 1] << 8));
                                s = pcm / 32768f;
                            }
                            else
                            {
                                s = MuLawToLinear(data[HeaderSize + i]);
                            }

                            stream.RingBuffer[stream.RingWrite] = s;
                            stream.RingWrite = (stream.RingWrite + 1) % RingCapacity;
                            if (stream.RingCount < MaxBufferedSamples)
                            {
                                stream.RingCount++;
                            }
                            else
                            {
                                stream.RingRead = (stream.RingRead + 1) % RingCapacity;
                            }
                        }
                        stream.LastReceiveTicks = nowTicks;
                    }

                    Interlocked.Exchange(ref _lastReceiveTicks, nowTicks);

                    // Relay incoming headset audio to all other connected headsets (excluding sender)
                    var srv = SpectatorServer.Instance;
                    if (srv != null && srv.IsRunning)
                    {
                        List<string> ips = srv.GetConnectedClientIps();
                        for (int i = 0; i < ips.Count; i++)
                        {
                            string targetIp = ips[i];
                            if (!string.Equals(targetIp, senderIp, StringComparison.OrdinalIgnoreCase))
                            {
                                TrySendBufferToIp(targetIp, data, data.Length);
                            }
                        }
                    }
                }
                catch (SocketException)
                {
                    if (_shouldStop) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch { }
            }
        }

        private void EnsureMicStarted()
        {
            if (_micStarted) return;

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                if (!_permissionRequested)
                {
                    _permissionRequested = true;
                    Permission.RequestUserPermission(Permission.Microphone);
                }
                return;
            }
#endif

            if (!HasMicrophone) return;

            // Null uses the OS default recording device instead of an arbitrary hardware/virtual index
            _micDevice = null;
            Microphone.GetDeviceCaps(_micDevice, out int minFreq, out int maxFreq);
            int requestedRate = (minFreq == 0 && maxFreq == 0)
                ? MicSampleRate
                : Mathf.Clamp(MicSampleRate, minFreq, maxFreq);

            _micClip = Microphone.Start(_micDevice, true, 2, requestedRate);
            _lastMicSamplePos = 0;
            _txAccumCount = 0;
            _captureResamplePos = 0.0;
            _capturePrevMono = 0f;
            _captureLpState = 0f;
            _captureHasPrev = false;

            if (_micClip != null)
            {
                _actualMicRate = Mathf.Max(8000, _micClip.frequency);
                _actualMicChannels = Mathf.Max(1, _micClip.channels);
                _rawCaptureBuffer = new float[MaxChunkFrames * _actualMicChannels];
                _micStarted = true;
                string avail = Microphone.devices != null ? string.Join(", ", Microphone.devices) : "none";
                Debug.Log($"[SpectatorVoiceChat] Microphone started: requested={requestedRate} Hz, rate={_actualMicRate} Hz, channels={_actualMicChannels}, devices=[{avail}]");
            }
        }

        private void StopMic()
        {
            if (!_micStarted) return;
            try
            {
                Microphone.End(_micDevice);
            }
            catch { }
            _micStarted = false;
            _micClip = null;
        }

        private void Update()
        {
            bool wantSend = !IsMuted || IsPushToTalkHeld;
            if (!wantSend)
            {
                if (_micStarted)
                {
                    _lastMicSamplePos = Mathf.Max(0, Microphone.GetPosition(_micDevice));
                }
                _txAccumCount = 0;
                _captureHasPrev = false;
                _captureResamplePos = 0.0;
                return;
            }

            if (!_micStarted)
            {
                EnsureMicStarted();
                if (!_micStarted) return;
            }

            if (!Microphone.IsRecording(_micDevice))
            {
                _micStarted = false;
                EnsureMicStarted();
                if (!_micStarted) return;
            }

            int curPos = Microphone.GetPosition(_micDevice);
            if (curPos < 0 || curPos == _lastMicSamplePos) return;

            int clipSamples = _micClip.samples;
            int availableFrames = curPos >= _lastMicSamplePos
                ? curPos - _lastMicSamplePos
                : (clipSamples - _lastMicSamplePos) + curPos;

            double inputStep = (double)_actualMicRate / MicSampleRate;
            bool applyLowPass = _actualMicRate >= 32000;
            int neededLen = MaxChunkFrames * _actualMicChannels;
            if (_rawCaptureBuffer == null || _rawCaptureBuffer.Length != neededLen)
            {
                _rawCaptureBuffer = new float[neededLen];
            }

            while (availableFrames > 0)
            {
                int chunkFrames = Mathf.Min(availableFrames, MaxChunkFrames);
                _micClip.GetData(_rawCaptureBuffer, _lastMicSamplePos);
                _lastMicSamplePos = (_lastMicSamplePos + chunkFrames) % clipSamples;
                availableFrames -= chunkFrames;

                for (int f = 0; f < chunkFrames; f++)
                {
                    float mono;
                    if (_actualMicChannels == 1)
                    {
                        mono = _rawCaptureBuffer[f];
                    }
                    else
                    {
                        float sum = 0f;
                        int baseIdx = f * _actualMicChannels;
                        for (int c = 0; c < _actualMicChannels; c++)
                        {
                            sum += _rawCaptureBuffer[baseIdx + c];
                        }
                        mono = sum / _actualMicChannels;
                    }

                    // Light 1-pole anti-aliasing smoothing before decimating 44.1/48 kHz mics to 16 kHz
                    if (applyLowPass)
                    {
                        _captureLpState += 0.5f * (mono - _captureLpState);
                        mono = _captureLpState;
                    }

                    if (!_captureHasPrev)
                    {
                        _capturePrevMono = mono;
                        _captureHasPrev = true;
                        _captureResamplePos = 0.0;
                    }

                    while (_captureResamplePos < 1.0)
                    {
                        float t = (float)_captureResamplePos;
                        float resampled = _capturePrevMono + (mono - _capturePrevMono) * t;
                        _txAccumBuffer[_txAccumCount++] = resampled;
                        if (_txAccumCount >= FrameSamples)
                        {
                            EncodeAndSendMuLaw();
                            _txAccumCount = 0;
                        }
                        _captureResamplePos += inputStep;
                    }

                    _captureResamplePos -= 1.0;
                    _capturePrevMono = mono;
                }
            }
        }

        private void EncodeAndSendMuLaw()
        {
            for (int i = 0; i < FrameSamples; i++)
            {
                _sendPacketBuffer[HeaderSize + i] = LinearToMuLaw(_txAccumBuffer[i]);
            }
            SendVoiceFrame();
        }

        private void SendVoiceFrame()
        {
            if (_udp == null) return;

            if (QuestSender.Instance != null && QuestSender.Instance.IsConnected &&
                !string.IsNullOrEmpty(QuestSender.Instance.TargetServerIp))
            {
                TrySendToIp(QuestSender.Instance.TargetServerIp);
                return;
            }

            if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
            {
                List<string> ips = SpectatorServer.Instance.GetConnectedClientIps();
                if (ips.Count > 0)
                {
                    for (int i = 0; i < ips.Count; i++)
                    {
                        TrySendToIp(ips[i]);
                    }
                    return;
                }
            }

            string fallbackIp;
            lock (_remoteLock)
            {
                fallbackIp = _lastRemoteIp;
            }
            if (!string.IsNullOrEmpty(fallbackIp))
            {
                TrySendToIp(fallbackIp);
            }
        }

        private void TrySendToIp(string ip)
        {
            TrySendBufferToIp(ip, _sendPacketBuffer, _sendPacketBuffer.Length);
        }

        private void TrySendBufferToIp(string ip, byte[] buffer, int length)
        {
            try
            {
                if (_udp != null && IPAddress.TryParse(ip, out IPAddress addr))
                {
                    _udp.Send(buffer, length, new IPEndPoint(addr, _voicePort));
                }
            }
            catch { }
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            if (data == null || data.Length == 0 || channels <= 0) return;

            Array.Clear(data, 0, data.Length);
            int frames = data.Length / channels;
            float step = (float)MicSampleRate / Mathf.Max(8000, _outputSampleRate);
            long nowTicks = DateTime.UtcNow.Ticks;
            bool mixedAny = false;

            lock (_ringLock)
            {
                for (int s = 0; s < _senderList.Count; s++)
                {
                    SenderStream stream = _senderList[s];
                    if (stream.RingCount == 0 && !stream.IsPlayingBuffer &&
                        Mathf.Abs(stream.CurrSample) < 0.0001f &&
                        (nowTicks - stream.LastReceiveTicks) > TimeSpan.TicksPerSecond * 3)
                    {
                        continue;
                    }

                    MixSenderStream(stream, data, frames, channels, step);
                    mixedAny = true;
                }
            }

            if (mixedAny)
            {
                for (int i = 0; i < data.Length; i++)
                {
                    data[i] = Mathf.Clamp(data[i], -0.98f, 0.98f);
                }
            }
        }

        private void MixSenderStream(SenderStream stream, float[] data, int frames, int channels, float step)
        {
            if (!stream.IsPlayingBuffer)
            {
                if (stream.RingCount >= PreBufferSamples)
                {
                    stream.IsPlayingBuffer = true;
                    stream.PrevSample = stream.CurrSample;
                    if (stream.RingCount > 0)
                    {
                        stream.CurrSample = stream.RingBuffer[stream.RingRead];
                        stream.RingRead = (stream.RingRead + 1) % RingCapacity;
                        stream.RingCount--;
                    }
                    stream.ResamplePhase = 0f;
                }
                else
                {
                    if (Mathf.Abs(stream.CurrSample) < 0.0001f)
                    {
                        stream.CurrSample = 0f;
                        stream.PrevSample = 0f;
                        return;
                    }
                    for (int f = 0; f < frames; f++)
                    {
                        stream.CurrSample *= 0.92f;
                        AddFrame(data, f, channels, stream.CurrSample * _playbackGain);
                    }
                    stream.PrevSample = stream.CurrSample;
                    return;
                }
            }

            for (int f = 0; f < frames; f++)
            {
                if (!stream.IsPlayingBuffer)
                {
                    stream.CurrSample *= 0.92f;
                    AddFrame(data, f, channels, stream.CurrSample * _playbackGain);
                    continue;
                }

                stream.ResamplePhase += step;
                while (stream.ResamplePhase >= 1f)
                {
                    if (stream.RingCount == 0)
                    {
                        stream.IsPlayingBuffer = false;
                        stream.ResamplePhase = 0f;
                        break;
                    }

                    stream.PrevSample = stream.CurrSample;
                    stream.CurrSample = stream.RingBuffer[stream.RingRead];
                    stream.RingRead = (stream.RingRead + 1) % RingCapacity;
                    stream.RingCount--;
                    stream.ResamplePhase -= 1f;
                }

                float sample = stream.IsPlayingBuffer
                    ? stream.PrevSample + (stream.CurrSample - stream.PrevSample) * Mathf.Clamp01(stream.ResamplePhase)
                    : stream.CurrSample;
                if (!stream.IsPlayingBuffer) stream.CurrSample *= 0.92f;

                AddFrame(data, f, channels, sample * _playbackGain);
            }
        }

        private static void AddFrame(float[] data, int frameIndex, int channels, float value)
        {
            int baseIdx = frameIndex * channels;
            for (int c = 0; c < channels; c++)
            {
                data[baseIdx + c] += value;
            }
        }

        private static byte LinearToMuLaw(float sample)
        {
            const int bias = 0x84;
            const int clip = 32635;

            int pcm = Mathf.Clamp(Mathf.RoundToInt(sample * 32767f), -32767, 32767);
            int sign = pcm < 0 ? 0x80 : 0;
            if (pcm < 0) pcm = -pcm;
            if (pcm > clip) pcm = clip;
            pcm += bias;

            int exponent = 7;
            for (int expMask = 0x4000; (pcm & expMask) == 0 && exponent > 0; exponent--, expMask >>= 1) { }

            int mantissa = (pcm >> (exponent + 3)) & 0x0F;
            return (byte)~(sign | (exponent << 4) | mantissa);
        }

        private static float MuLawToLinear(byte uVal)
        {
            const int bias = 0x84;
            uVal = (byte)~uVal;
            int sign = uVal & 0x80;
            int exponent = (uVal & 0x70) >> 4;
            int data = uVal & 0x0F;
            int sample = ((data << 3) + bias) << exponent;
            sample -= bias;
            if (sign != 0) sample = -sample;
            return sample / 32768f;
        }
    }
}

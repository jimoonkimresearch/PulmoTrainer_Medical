using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.UI;
using PulmoTrainer.Bluetooth;
using PulmoTrainer.Telemetry;
using UnityEngine.SceneManagement;
using ArduinoBluetoothAPI;

public class BluetoothManager : MonoBehaviour
{
    [SerializeField]
    private string boudRate = "115200";

    [SerializeField]
    private int timeOut = 110;

    [SerializeField]
    private Text sensorText;
    public Text vrSensorText;

    float pressure = 0.0f;

    private Coroutine sensorCo;

    private readonly PulmoBluetoothPermissions permissions = new PulmoBluetoothPermissions();
    private PulmoBluetoothStatusView statusView;
    private bool shuttingDown;
    private const string PressureServiceUuid = "00000000-0000-0000-0000-000000001101";
    private const string PressureCharacteristicUuid = "00000000-0000-0000-0000-000000002101";

    [SerializeField, Min(0.25f)]
    private float firstPressureTimeoutSeconds = 5f;
    private float firstPressureDeadline;
    private bool dataWaitExpired;
    private string dataWaitDetail;
    private bool receivedPressure;
    [Flags]
    private enum PacketReport { None = 0, Notification = 1, WrongChannel = 2, Short = 4, InvalidFloat = 8 }
    private PacketReport packetReports;
    private bool wasConnected;
    [SerializeField, Min(0.25f)] private float reconnectDelaySeconds = 3f;
    private bool scanPending;
    private bool connectionPending;
    private bool subscriptionStarted;
    private Coroutine retryCoroutine;
    private float nextConnectionCheck;
    private bool bluetoothEnableRequested;
    private bool locationSettingsRequested;
    private bool applicationPaused;
    public string ConnectionStatus { get; private set; } = "권한 확인 중";

    private bool checkSerial = false;
    // Legacy serialized flag retained for scene compatibility.
    public bool checkingBLE = true;
    
    private int serialNum = 0;
    string serialNameToConnect = null;

    //In-game
    public GameObject logging = null;
    public GameObject currGameManager = null;
    private float outtakeTime = 0f;

    //인식된 블루투스 인스턴스
    public BluetoothHelper bluetoothHelperInstance = null;
    public BluetoothDevice pressureModule = null;

    //연결된 블루투스 장치에서 구독할 서비스와 캐릭터리스틱
    BluetoothHelperService pressureService = null;
    BluetoothHelperCharacteristic pressureLevelChar = null;

    //읽어온 byte data를 float으로 인코딩할 Union과 비슷한 형식의 FieldOffset 적용한 struct
    [StructLayout(LayoutKind.Explicit)]
    public struct encoder
    {
        [FieldOffset(0)]
        public float encodedFloat;

        [FieldOffset(0)]
        public byte byte0;

        [FieldOffset(1)]
        public byte byte1;

        [FieldOffset(2)]
        public byte byte2;

        [FieldOffset(3)]
        public byte byte3;
    }
    public encoder readData;

    //PC용 데이터 저장 리스트   
    public List<string[]> dataList = new List<string[]>();
    public struct inputSensorData
    {
        public List<string[]> dataList;
        public string savePath;
    }
    inputSensorData forSendingMessage;

    //Singleton
    public static BluetoothManager instance = null;
    private void Awake()
    {
#if UNITY_EDITOR_WIN
        // The editor simulator owns pressure input for this Play session. Skip initialization
        // before subscribing to scene events; a disabled BLE coroutine must not overwrite it.
        if (EditorSimulation.IsRunning)
        {
            enabled = false;
            return;
        }
#endif
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        DontDestroyOnLoad(gameObject);
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void RestartSensorCoroutine()
    {
        if (sensorCo != null)
        {
            StopCoroutine(sensorCo);
            sensorCo = null;
        }

        if (currGameManager != null)
            sensorCo = StartCoroutine(displaySensorData());
    }

    void OnSceneLoaded (Scene scene, LoadSceneMode mode)
    {
        BindStatusView(scene);
        switch (scene.name)
        {
            case ("0. Tutorial"):
                currGameManager = GameObject.Find("TutorialGameManager");
                RestartSensorCoroutine();
                break;
            case ("0. BreathTest"):
                currGameManager = GameObject.Find("BreathTestGameManager");
                RestartSensorCoroutine();
                break;
            case ("1-1. RocketGame"):
                currGameManager = GameObject.Find("RocketGameManager");
                RestartSensorCoroutine();
                break;
            case ("1-2. RocketStage2"):
                currGameManager = GameObject.Find("RocketGameManager");
                RestartSensorCoroutine();
                //Start();
                break;
            case ("1-345. RocketStage345"):
                currGameManager = GameObject.Find("RocketGameManager");
                RestartSensorCoroutine();
                //Start();
                break;
            case ("2. CandleBlowing"):
                currGameManager = GameObject.Find("CandleGameManager");
                RestartSensorCoroutine();
                break;
            case ("3. Inhaler"):
                currGameManager = GameObject.Find("InhaleGameManager");
                RestartSensorCoroutine();
                break;
            default:
                currGameManager = null;
                break;
        }

    }

    IEnumerator displaySensorData()
    {
        while(true)
        {
            //씬에따른 차이 있어 수정필요
            //sensorText.text = pressure.ToString();
            //vrSensorText.text = pressure.ToString();

            if (currGameManager != null)
            {
                currGameManager.SendMessage("SetsensorData", pressure, SendMessageOptions.DontRequireReceiver);
                Telemetry.Pressure?.BleDelivered(currGameManager, pressure,
                    wasConnected && receivedPressure && !shuttingDown);
            }
            //currGameManager.SendMessage("SetsensorData", pressure);
            //호흡데이터저장테스트용
            //dataList.Add(dataToArray(sensorText.text));
            yield return null;
        }
        
    }

    private IEnumerator Start()
    {
        BindStatusView(SceneManager.GetActiveScene());
        logging = GameObject.Find("LoggingManager");
        Debug.Log("[PulmoBLE] Checking permissions.", this);
        yield return permissions.RequestAccess();
        Debug.Log("[PulmoBLE] Permissions granted: " + permissions.IsGranted, this);
        if (!permissions.IsGranted)
        {
            SetStatus("권한 허용 필요");
            // Do not repeat permission dialogs. Resume if access is granted in Settings.
            while (!shuttingDown && !permissions.HasRequiredAccess())
                yield return new WaitForSecondsRealtime(1f);
        }
        if (!shuttingDown) InitializeBluetooth();
    }

    private void InitializeBluetooth()
    {
        if (bluetoothHelperInstance != null || shuttingDown) return;
        try
        {
            BluetoothHelper.BLE = true;
            bluetoothHelperInstance = BluetoothHelper.GetInstance();
            bluetoothHelperInstance.OnConnected += onConnected;
            bluetoothHelperInstance.OnConnectionFailed += OnConnectionFailed;
            bluetoothHelperInstance.OnScanEnded += OnScanEnded;
            bluetoothHelperInstance.OnServiceNotFound += OnServiceNotFound;
            bluetoothHelperInstance.OnCharacteristicNotFound += OnCharacteristicNotFound;
            bluetoothHelperInstance.OnCharacteristicChanged += OnCharacteristicChanged;
#if UNITY_ANDROID && !UNITY_EDITOR
            bluetoothHelperInstance.OnConnected -= IgnorePending;
            bluetoothHelperInstance.OnConnectionFailed -= IgnorePending;
            bluetoothHelperInstance.OnScanEnded -= IgnorePending;
            bluetoothHelperInstance.OnServiceNotFound -= IgnorePending;
            bluetoothHelperInstance.OnCharacteristicNotFound -= IgnorePending;
            bluetoothHelperInstance.OnCharacteristicChanged -= IgnorePending;
#endif

            StartDeviceScan();
        }
        catch (Exception ex)
        {
            SetStatus("블루투스 초기화 실패");
            Debug.LogError("[PulmoBLE] " + ex, this);
        }
    }

    private bool PrepareForConnection()
    {
        if (applicationPaused) return false;
        if (!permissions.HasRequiredAccess())
        {
            SetStatus("권한 허용 필요 · 설정 후 자동 연결");
            return false;
        }
        if (!bluetoothHelperInstance.IsBluetoothEnabled())
        {
            SetStatus("블루투스 켜기 필요 · 켜지면 자동 연결");
            if (!bluetoothEnableRequested)
            {
                bluetoothEnableRequested = true;
                // The bundled parameterless API launches Android ACTION_REQUEST_ENABLE.
                // Request once per OFF period; a refusal must not cause a dialog loop.
                bluetoothHelperInstance.EnableBluetooth();
            }
            return false;
        }
        bluetoothEnableRequested = false;

        // The legacy scanner requires foreground location and a GPS/network provider.
        // Keep those requirements instead of falling back to a manual device picker.
        if (!permissions.IsLocationServiceEnabled())
        {
            SetStatus("위치 서비스 켜기 필요 · 설정 후 자동 연결");
            if (!locationSettingsRequested)
            {
                locationSettingsRequested = true;
                permissions.OpenLocationSettings();
            }
            return false;
        }
        locationSettingsRequested = false;
        return true;
    }

    private void StartDeviceScan()
    {
        if (shuttingDown || bluetoothHelperInstance == null || scanPending || connectionPending || wasConnected) return;
        try
        {
            if (!PrepareForConnection())
            {
                QueueRetry();
                return;
            }
            SetStatus("센서 검색 중");
            scanPending = true;
            bool started = bluetoothHelperInstance.ScanNearbyDevices();
            if (!started) scanPending = false;
            TraceBle("Scan started: " + started);
            if (!started)
            {
                SetStatus("검색 재시도 대기");
                QueueRetry();
            }
        }
        catch (Exception ex)
        {
            scanPending = false;
            Debug.LogError("[PulmoBLE] Scan failed: " + ex, this);
            SetStatus("검색 재시도 대기");
            QueueRetry();
        }
    }

    private void OnScanEnded(BluetoothHelper helper, LinkedList<BluetoothDevice> devices)
    {
        if (shuttingDown || helper != bluetoothHelperInstance || !scanPending) return;
        scanPending = false;
        TraceBle("Scan completed: results=" + (devices == null ? 0 : devices.Count));
        int candidates = SelectSensor(devices, out string actualName);
        if (candidates != 1)
        {
            SetStatus(candidates == 0 ? "호흡 센서 대기 · 자동 재검색" : "센서 여러 대 · 한 대만 켜 주세요");
            QueueRetry();
            return;
        }

        BeginConnection(actualName);
    }

    // Device addresses identify duplicate observations within THIS scan only. Unknown
    // identities count separately; two supported peripherals must never trigger first-match GATT.
    private int SelectSensor(LinkedList<BluetoothDevice> devices, out string actualName)
    {
        actualName = null;
        if (devices == null) return 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int candidates = 0;
        foreach (var device in devices)
        {
            string name = device?.DeviceName;
            bool supported = string.Equals(name, "Breat", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(name, "BreatheInput", StringComparison.OrdinalIgnoreCase);
            TraceBle("Scan device: name='" + LogName(name) + "' supported=" + supported);
            if (!supported) continue;
            string address = device.DeviceAddress;
            if (!string.IsNullOrWhiteSpace(address) && !seen.Add(address)) continue;
            if (++candidates == 1) actualName = name;
        }
        if (candidates != 1) actualName = null;
        TraceBle("Scan selection: distinct supported candidates=" + candidates);
        return candidates;
    }

    private static string LogName(string name)
    {
        return name == null ? "<unnamed>" : name.Replace('\r', ' ').Replace('\n', ' ');
    }

    [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
    private void TraceBle(string message) { Debug.Log("[PulmoBLE] " + message, this); }

    private void BeginConnection(string actualName)
    {
        if (shuttingDown || bluetoothHelperInstance == null || connectionPending || wasConnected) return;
        try
        {
            if (!PrepareForConnection())
            {
                QueueRetry();
                return;
            }
            // The native scanner resolves the cached peripheral with Java String.equals.
            // Pass the exact spelling seen on air, not a normalized alias or fixed MAC.
            bluetoothHelperInstance.setDeviceName(actualName);
            connectionPending = true;
            receivedPressure = false;
            SetStatus("센서 연결 중");
            TraceBle("GATT connect requested: name='" + actualName + "'");
            bluetoothHelperInstance.Connect();
        }
        catch (Exception ex)
        {
            connectionPending = false;
            Debug.LogError("[PulmoBLE] GATT connect request failed: " + ex, this);
            SetStatus("센서 재검색 대기");
            QueueRetry();
        }
    }

    private void OnConnectionFailed(BluetoothHelper helper)
    {
        if (shuttingDown || helper != bluetoothHelperInstance || (!connectionPending && !wasConnected)) return;
        TraceBle(wasConnected ? "GATT link lost (failure callback)." : "GATT connection failed before ready callback.");
        connectionPending = false;
        wasConnected = false;
        subscriptionStarted = false;
        pressure = 0f;
        receivedPressure = false;
        Telemetry.Pressure?.BleLinkChanged(false);
        Debug.LogWarning("[PulmoBLE] Connection failed.", this);
        SetStatus("센서 재연결 대기");
        QueueRetry();
    }

    private void QueueRetry()
    {
        if (shuttingDown || retryCoroutine != null) return;
        retryCoroutine = StartCoroutine(RetryAfterDelay());
    }

    private IEnumerator RetryAfterDelay()
    {
        // Yield before another native call: even a synchronous failure cannot recurse.
        yield return new WaitForSecondsRealtime(Mathf.Max(0.25f, reconnectDelaySeconds));
        while (!shuttingDown && applicationPaused)
            yield return new WaitForSecondsRealtime(1f);
        retryCoroutine = null;
        if (shuttingDown || bluetoothHelperInstance == null || wasConnected) yield break;
        // Always refresh discovery by name. Power-cycling Breat must not depend on
        // a cached address or a device chosen in a previous Companion picker.
        TraceBle("Retry: fresh scan for a unique supported sensor.");
        StartDeviceScan();
    }

    public void onConnected(BluetoothHelper helper)
    {
        if (shuttingDown || helper != bluetoothHelperInstance || !connectionPending || subscriptionStarted) return;
        connectionPending = false;
        scanPending = false;
        subscriptionStarted = true;
        wasConnected = true;
        receivedPressure = false;
        Telemetry.Pressure?.BleLinkChanged(true);
        packetReports = PacketReport.None;
        dataWaitDetail = null;
        dataWaitExpired = false;
        firstPressureDeadline = Time.realtimeSinceStartup + Mathf.Max(0.25f, firstPressureTimeoutSeconds);
        SetStatus("연결됨 · 데이터 대기");
        TraceBle("GATT connected (plugin ready callback).");
        InspectPressureChannel(helper);

        // Keep the original service, characteristic, and Subscribe -> StartListening order.
        pressureService = new BluetoothHelperService(PressureServiceUuid);
        pressureLevelChar = new BluetoothHelperCharacteristic(PressureCharacteristicUuid);
        pressureService.addCharacteristic(pressureLevelChar);
        try
        {
            helper.Subscribe(pressureService);
            TraceBle("Subscribe request submitted (not a CCCD acknowledgement); waiting for pressure notifications.");
        }
        catch (Exception ex)
        {
            NoteDataWaitDetail("구독 오류");
            Debug.LogError("[PulmoBLE] Subscribe failed. Connection was not reset.", this);
            Debug.LogError("[PulmoBLE] " + ex, this);
            return;
        }

        try
        {
            helper.StartListening();
            TraceBle("StartListening returned.");
        }
        catch (Exception ex)
        {
            // A legacy stream-listening error does not prove BLE Subscribe failed.
            // Keep any active notification subscription and report the actual failing stage.
            NoteDataWaitDetail("수신 시작 오류");
            Debug.LogError("[PulmoBLE] StartListening failed after Subscribe returned. Connection was not reset.", this);
            Debug.LogError("[PulmoBLE] " + ex, this);
        }
    }

    private void InspectPressureChannel(BluetoothHelper helper)
    {
        // Android populates this snapshot during GATT service discovery before OnConnected.
        // Diagnostics must not abort the existing subscription if the snapshot is unavailable.
        try
        {
            var services = helper.getGattServices();
            if (services == null) { TraceBle("GATT discovery snapshot unavailable."); return; }
            bool foundService = false, foundCharacteristic = false, unknownCharacteristics = false;
            foreach (var service in services)
            {
                if (service == null) continue;
                string id = service.getName();
                bool expected = SameUuid(id, PressureServiceUuid);
                TraceBle("Discovered service=" + id + " pressureService=" + expected);
                if (!expected) continue;
                foundService = true;
                var characteristics = service.getCharacteristics();
                if (characteristics == null) { unknownCharacteristics = true; continue; }
                foreach (var item in characteristics)
                {
                    if (item == null) continue;
                    string characteristicId = item.getName();
                    bool matches = SameUuid(characteristicId, PressureCharacteristicUuid);
                    TraceBle("Discovered characteristic=" + characteristicId + " pressureCharacteristic=" + matches);
                    foundCharacteristic |= matches;
                }
            }
            TraceBle("Expected service=" + PressureServiceUuid + " found=" + foundService +
                ", characteristic=" + PressureCharacteristicUuid + " found=" +
                (foundCharacteristic ? "True" : unknownCharacteristics ? "unknown" : "False"));
            if (!foundService) NoteDataWaitDetail("센서 서비스 없음");
            else if (!foundCharacteristic && !unknownCharacteristics) NoteDataWaitDetail("압력 특성 없음");
        }
        catch (Exception ex) { TraceBle("GATT discovery snapshot unavailable: " + ex.Message); }
    }

    private static bool SameUuid(string actual, string expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    private bool FirstPacketReport(PacketReport kind)
    {
        if ((packetReports & kind) != 0) return false;
        packetReports |= kind;
        return true;
    }

    private void OnCharacteristicChanged(BluetoothHelper helper, byte[] value,
        BluetoothHelperCharacteristic characteristic)
    {
        if (shuttingDown || helper != bluetoothHelperInstance || !wasConnected) return;
        int length = value == null ? 0 : value.Length;
        string service = characteristic?.getService();
        string channel = characteristic?.getName();
        if (FirstPacketReport(PacketReport.Notification))
            TraceBle("First notification: service=" + service + " characteristic=" + channel + " payloadBytes=" + length);
        if (!SameUuid(service, PressureServiceUuid) || !SameUuid(channel, PressureCharacteristicUuid))
        {
            if (FirstPacketReport(PacketReport.WrongChannel))
                TraceBle("Ignored notification outside pressure channel: service=" + service + " characteristic=" + channel);
            return;
        }
        if (length < 4)
        {
            Telemetry.Pressure?.BleRejected("InvalidLength");
            if (FirstPacketReport(PacketReport.Short))
                TraceBle("Invalid pressure payload: payloadBytes=" + length + ", expected at least 4.");
            return;
        }
        // Use the original first-four-byte binary float and preserve the inhalation/exhalation sign.
        encoder sample = new encoder { byte0 = value[0], byte1 = value[1], byte2 = value[2], byte3 = value[3] };
        if (float.IsNaN(sample.encodedFloat) || float.IsInfinity(sample.encodedFloat))
        {
            Telemetry.Pressure?.BleRejected("InvalidFloat");
            if (FirstPacketReport(PacketReport.InvalidFloat))
                TraceBle("Invalid pressure float=" + sample.encodedFloat + " payloadBytes=" + length);
            return;
        }
        readData = sample;
        pressure = sample.encodedFloat;
        Telemetry.Pressure?.BleReceived(sample.encodedFloat);
        if (!receivedPressure)
        {
            receivedPressure = true;
            SetStatus("연결됨");
            TraceBle("First valid pressure=" + pressure.ToString("R", CultureInfo.InvariantCulture) +
                " payloadBytes=" + length);
        }
    }

    private void NoteDataWaitDetail(string detail, bool discoveryError = false)
    {
        if (receivedPressure || (dataWaitDetail != null && !discoveryError)) return;
        dataWaitDetail = detail;
        SetStatus(dataWaitExpired ? "연결됨 · 센서 데이터 없음 (" + detail + ")" : "연결됨 · " + detail);
    }

    private void OnServiceNotFound(BluetoothHelper helper, string service)
    {
        if (shuttingDown || helper != bluetoothHelperInstance || !wasConnected) return;
        TraceBle("GATT missing service: " + service);
        if (SameUuid(service, PressureServiceUuid)) NoteDataWaitDetail("센서 서비스 없음", true);
    }

    private void OnCharacteristicNotFound(BluetoothHelper helper, string service, string characteristic)
    {
        if (shuttingDown || helper != bluetoothHelperInstance || !wasConnected) return;
        TraceBle("GATT missing characteristic: " + service + "/" + characteristic);
        if (SameUuid(service, PressureServiceUuid) && SameUuid(characteristic, PressureCharacteristicUuid))
            NoteDataWaitDetail("압력 특성 없음", true);
    }

    private void CheckFirstPressureTimeout()
    {
        if (receivedPressure || dataWaitExpired || Time.realtimeSinceStartup < firstPressureDeadline) return;
        dataWaitExpired = true;
        SetStatus(dataWaitDetail == null ? "연결됨 · 센서 데이터 없음" : "연결됨 · 센서 데이터 없음 (" + dataWaitDetail + ")");
        TraceBle("First valid pressure timed out. First notification received=" +
            ((packetReports & PacketReport.Notification) != 0) + "; link and subscription retained.");
    }

    private void Update()
    {
        // Monitoring belongs to the connection service, independent of status-text visibility.
        if (shuttingDown || bluetoothHelperInstance == null || !wasConnected ||
            Time.realtimeSinceStartup < nextConnectionCheck) return;
        nextConnectionCheck = Time.realtimeSinceStartup + 0.5f;
        if (bluetoothHelperInstance.isConnected())
        {
            CheckFirstPressureTimeout();
            return;
        }
        wasConnected = false;
        connectionPending = false;
        subscriptionStarted = false;
        receivedPressure = false;
        pressure = 0f;
        Telemetry.Pressure?.BleLinkChanged(false);
        Debug.LogWarning("[PulmoBLE] Connection lost.", this);
        SetStatus("센서 재연결 대기");
        QueueRetry();
    }

    private void OnApplicationPause(bool paused) { applicationPaused = paused; }

    private void SetStatus(string status)
    {
        if (ConnectionStatus == status) return;
        ConnectionStatus = status;
        if (statusView != null) statusView.SetStatus(status);
        Debug.Log("[PulmoBLE] " + status, this);
    }

    private void BindStatusView(Scene scene)
    {
        statusView = null;
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (Text label in root.GetComponentsInChildren<Text>(true))
            {
                if (label.name != "ArduinoState") continue;
                statusView = label.GetComponent<PulmoBluetoothStatusView>();
                if (statusView == null) statusView = label.gameObject.AddComponent<PulmoBluetoothStatusView>();
                statusView.Initialize(label);
                statusView.SetStatus(ConnectionStatus);
                return;
            }
        }
    }

    private void OnApplicationQuit() { QuitBLE(); }
    private void OnDestroy()
    {
        if (instance != this) return;
        QuitBLE();
        instance = null;
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    // The Android helper invokes its current delegate when a queued notification
    // drains, even after Disconnect. Leave only static sinks during the menu.
    private static void IgnorePending(BluetoothHelper _) { }
    private static void IgnorePending(BluetoothHelper _, LinkedList<BluetoothDevice> devices) { }
    private static void IgnorePending(BluetoothHelper _, string service) { }
    private static void IgnorePending(BluetoothHelper _, string service, string characteristic) { }
    private static void IgnorePending(BluetoothHelper _, byte[] value, BluetoothHelperCharacteristic channel) { }
#endif

    public void QuitBLE()
    {
        if (shuttingDown) return;
        shuttingDown = true;
        SceneManager.sceneLoaded -= OnSceneLoaded;
        StopAllCoroutines();
        sensorCo = null;
        retryCoroutine = null;
        currGameManager = null;
        scanPending = false;
        connectionPending = false;
        wasConnected = subscriptionStarted = receivedPressure = false;
        pressure = 0f;
        Telemetry.Pressure?.BleLinkChanged(false);
        SetStatus("블루투스 종료");
        if (bluetoothHelperInstance == null) return;
#if UNITY_ANDROID && !UNITY_EDITOR
        bluetoothHelperInstance.OnConnected += IgnorePending;
        bluetoothHelperInstance.OnConnectionFailed += IgnorePending;
        bluetoothHelperInstance.OnScanEnded += IgnorePending;
        bluetoothHelperInstance.OnServiceNotFound += IgnorePending;
        bluetoothHelperInstance.OnCharacteristicNotFound += IgnorePending;
        bluetoothHelperInstance.OnCharacteristicChanged += IgnorePending;
#endif
        bluetoothHelperInstance.OnConnected -= onConnected;
        bluetoothHelperInstance.OnConnectionFailed -= OnConnectionFailed;
        bluetoothHelperInstance.OnScanEnded -= OnScanEnded;
        bluetoothHelperInstance.OnServiceNotFound -= OnServiceNotFound;
        bluetoothHelperInstance.OnCharacteristicNotFound -= OnCharacteristicNotFound;
        bluetoothHelperInstance.OnCharacteristicChanged -= OnCharacteristicChanged;
        try { bluetoothHelperInstance.Disconnect(); }
        catch (Exception ex) { Debug.LogWarning("[PulmoBLE] Shutdown: " + ex.Message, this); }
        bluetoothHelperInstance = null;
    }
}

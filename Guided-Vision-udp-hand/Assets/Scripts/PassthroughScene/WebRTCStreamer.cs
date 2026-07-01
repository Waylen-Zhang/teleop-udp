
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using UnityEngine.Networking;
using OVRSimpleJSON;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System;

[System.Serializable]
public class HeadsetData
{
    public long timestamp;
    public Vector3 HPosition;
    public Quaternion HRotation;
    public Vector3 LPosition;
    public Quaternion LRotation;
    public Vector2 LThumbstick;
    public float LIndexTrigger;
    public float LHandTrigger;
    public bool LButtonOne;
    public bool LButtonTwo;
    public bool LButtonThumbstick;
    public Vector3 RPosition;
    public Quaternion RRotation;
    public Vector2 RThumbstick;
    public float RIndexTrigger;
    public float RHandTrigger;
    public bool RButtonOne;
    public bool RButtonTwo;
    public bool RButtonThumbstick;
    public Vector3[] LeftFingerPositions = new Vector3[20];
    public Quaternion[] LeftFingerRotations = new Quaternion[20];
    public Vector3[] RightFingerPositions = new Vector3[20];
    public Quaternion[] RightFingerRotations = new Quaternion[20];
}

public class WebRTCStreamer : MonoBehaviour
{ 
    public RawImage leftImage;
    public RawImage rightImage;
    public Transform headset;
    public Transform leftController;
    public Transform rightController;
    public GameObject leftArmVisual;
    public GameObject rightArmVisual;
    public TextMeshProUGUI headWarningText;
    public TextMeshProUGUI infoText;
    public TextMeshProUGUI debugText;
    public float dataFrequency = 20f;
    public float videoFrequency = 30f;

    public OVRHand leftHand;
    public OVRSkeleton leftSkeleton;
    public OVRHand rightHand;
    public OVRSkeleton rightSkeleton;
 
    [Header("UDP配置")]
    public string serverIP = "10.192.1.3";
    public int leftVideoPort = 8001;
    public int rightVideoPort = 8002;
    public int dataPort = 8003;
    public int statusPort = 8004;
    public int videoWidth = 1920;
    public int videoHeight = 1080;
 
    private Texture2D receivedLeftTexture = null;
    private Texture2D receivedRightTexture = null;
    private Texture2D leftTexture = null;
    private Texture2D rightTexture = null;
    private int videoTrackCount = 0;

    private HeadsetData headsetData;
    private float dataTimer = 0f;
 
    private object dataChannelReceiveLock = new object();
    private bool headOutOfSync = false;
    private bool leftOutOfSync = false;
    private Vector3 leftArmPosition = Vector3.zero;
    private Quaternion leftArmRotation = Quaternion.identity;
    private bool rightOutOfSync = false;
    private Vector3 rightArmPosition = Vector3.zero;
    private Quaternion rightArmRotation = Quaternion.identity;
 
    private UdpClient leftVideoClient;
    private UdpClient rightVideoClient;
    private UdpClient dataSendClient;
    private UdpClient statusReceiveClient;
    
    private IPEndPoint serverEndPoint;
    private IPEndPoint statusEndPoint;
     
    private Thread leftVideoThread;
    private Thread rightVideoThread;
    private Thread statusReceiveThread;
    private volatile bool isRunning = false;
     
    private byte[] leftVideoBuffer;
    private byte[] rightVideoBuffer;
    private bool leftFrameReady = false;
    private bool rightFrameReady = false;
    private readonly object leftFrameLock = new object();
    private readonly object rightFrameLock = new object();
     
    private float leftFrameTimer = 0f;
    private float rightFrameTimer = 0f;

    private string robotID = null;
    private string projectID = null;
    private string password = null;

    public long GetCurrentUnixTimestamp() {
        TimeSpan timeSpan = DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return (long)timeSpan.TotalMilliseconds;
    }

    public Transform GetBoneTransform(OVRSkeleton skeleton, OVRSkeleton.BoneId boneId)
	{
	    if (skeleton == null || skeleton.Bones == null)
		return null;

	    foreach (var bone in skeleton.Bones)
	    {
		if (bone.Id == boneId)
		    return bone.Transform;
	    }

	    return null;
	}

    void Start()
    {         
        robotID = PlayerPrefs.GetString("RobotID");
        projectID = PlayerPrefs.GetString("ProjectID");
        password = PlayerPrefs.GetString("Password");
        dataFrequency = PlayerPrefs.GetFloat("DataSendFrequency", 20f);
        videoFrequency = PlayerPrefs.GetFloat("VideoRenderFrequency", 30f);

        // UDP配置
        serverIP = PlayerPrefs.GetString("Password", "10.192.1.3");
        // serverIP = PlayerPrefs.GetString("Password");
        leftVideoPort = PlayerPrefs.GetInt("LeftVideoPort", 8001);
        rightVideoPort = PlayerPrefs.GetInt("RightVideoPort", 8002);
        dataPort = PlayerPrefs.GetInt("DataPort", 8003);
        statusPort = PlayerPrefs.GetInt("StatusPort", 8004);

        headsetData = new HeadsetData();
        
        // 初始化视频
        InitializeVideoTextures();
        
        // 启动UDP连接
        StartUDPConnection();
        
        // 启动协程 
        StartCoroutine(ConvertLeftFrame());
        StartCoroutine(ConvertRightFrame());
    }

    void InitializeVideoTextures()
    { 
        leftTexture = new Texture2D(videoWidth, videoHeight, TextureFormat.RGB24, false);
        rightTexture = new Texture2D(videoWidth, videoHeight, TextureFormat.RGB24, false);
         
        leftImage.texture = leftTexture;
        rightImage.texture = rightTexture;
         
        Color[] blackPixels = new Color[videoWidth * videoHeight];
        for (int i = 0; i < blackPixels.Length; i++)
        {
            blackPixels[i] = Color.black;
        }
        
        leftTexture.SetPixels(blackPixels);
        rightTexture.SetPixels(blackPixels);
        leftTexture.Apply();
        rightTexture.Apply();
        
        videoTrackCount = 2;  
    }

    void StartUDPConnection()
    {
        try
        {
            // 初始化UDP客户端
            leftVideoClient = new UdpClient(leftVideoPort);
            rightVideoClient = new UdpClient(rightVideoPort);
            dataSendClient = new UdpClient();
            statusReceiveClient = new UdpClient(statusPort);
            
            // 设置服务器端点
            serverEndPoint = new IPEndPoint(IPAddress.Parse(serverIP), dataPort);
            statusEndPoint = new IPEndPoint(IPAddress.Any, statusPort);
            
            // 设置接收缓冲区
            leftVideoClient.Client.ReceiveBufferSize = 2 * 1024 * 1024; // 2MB
            rightVideoClient.Client.ReceiveBufferSize = 2 * 1024 * 1024; // 2MB
            statusReceiveClient.Client.ReceiveBufferSize = 64 * 1024; // 64KB
            
            isRunning = true;
            
            // 启动接收线程
            leftVideoThread = new Thread(ReceiveLeftVideo) { IsBackground = true };
            rightVideoThread = new Thread(ReceiveRightVideo) { IsBackground = true };
            statusReceiveThread = new Thread(ReceiveStatusData) { IsBackground = true };
            
            leftVideoThread.Start();
            rightVideoThread.Start();
            statusReceiveThread.Start();
            
            Debug.Log($"UDP连接建立成功 - 服务器: {serverIP}");
            debugText.text = "UDP连接已建立";
        }
        catch (Exception e)
        {
            Debug.LogError($"UDP连接失败: {e.Message}");
            debugText.text = $"UDP连接失败: {e.Message}";
        }
    }

    void ReceiveLeftVideo()
    {
        IPEndPoint remoteEndPoint = new IPEndPoint(IPAddress.Any, 0);
        
        while (isRunning)
        {
            try
            {
                byte[] data = leftVideoClient.Receive(ref remoteEndPoint);
                
                if (data.Length > 0)
                {
                    lock (leftFrameLock)
                    {
                        leftVideoBuffer = new byte[data.Length];
                        Array.Copy(data, leftVideoBuffer, data.Length);
                        leftFrameReady = true;
                    }
                }
            }
            catch (SocketException e)
            {
                if (isRunning)
                {
                    Debug.LogWarning($"左眼视频接收异常: {e.Message}");
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"左眼视频接收错误: {e.Message}");
            }
        }
    }

    void ReceiveRightVideo()
    {
        IPEndPoint remoteEndPoint = new IPEndPoint(IPAddress.Any, 0);
        
        while (isRunning)
        {
            try
            {
                byte[] data = rightVideoClient.Receive(ref remoteEndPoint);
                
                if (data.Length > 0)
                {
                    lock (rightFrameLock)
                    {
                        rightVideoBuffer = new byte[data.Length];
                        Array.Copy(data, rightVideoBuffer, data.Length);
                        rightFrameReady = true;
                    }
                }
            }
            catch (SocketException e)
            {
                if (isRunning)
                {
                    Debug.LogWarning($"右眼视频接收异常: {e.Message}");
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"右眼视频接收错误: {e.Message}");
            }
        }
    }

    void ReceiveStatusData()
    {
        IPEndPoint remoteEndPoint = new IPEndPoint(IPAddress.Any, 0);
        
        while (isRunning)
        {
            try
            {
                byte[] data = statusReceiveClient.Receive(ref remoteEndPoint);
                string message = System.Text.Encoding.UTF8.GetString(data);
                
                JSONNode json = JSON.Parse(message);
                
                bool headSync = json["headOutOfSync"].AsBool;
                bool leftSync = json["leftOutOfSync"].AsBool;
                bool rightSync = json["rightOutOfSync"].AsBool; 
                string info = json["info"];
                Vector3 rightPosition = new Vector3(json["rightArmPosition"][0].AsFloat, json["rightArmPosition"][1].AsFloat, json["rightArmPosition"][2].AsFloat);
                Quaternion rightRotation = new Quaternion(json["rightArmRotation"][0].AsFloat, json["rightArmRotation"][1].AsFloat, json["rightArmRotation"][2].AsFloat, json["rightArmRotation"][3].AsFloat);
                Vector3 leftPosition = new Vector3(json["leftArmPosition"][0].AsFloat, json["leftArmPosition"][1].AsFloat, json["leftArmPosition"][2].AsFloat);
                Quaternion leftRotation = new Quaternion(json["leftArmRotation"][0].AsFloat, json["leftArmRotation"][1].AsFloat, json["leftArmRotation"][2].AsFloat, json["leftArmRotation"][3].AsFloat);

                lock (dataChannelReceiveLock)
                {
                    headOutOfSync = headSync;
                    leftOutOfSync = leftSync;
                    rightOutOfSync = rightSync;
                    leftArmPosition = leftPosition;
                    leftArmRotation = leftRotation;
                    rightArmPosition = rightPosition;
                    rightArmRotation = rightRotation;
                }
                
                MainThreadDispatcher.Instance.Enqueue(() => {
                    infoText.text = info;
                });
            }
            catch (SocketException e)
            {
                if (isRunning)
                {
                    Debug.LogWarning($"状态数据接收异常: {e.Message}");
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"状态数据处理错误: {e.Message}");
            }
        }
    }

    void UpdateTextureFromBytes(Texture2D texture, byte[] data)
    {
        try
        { 
            if (data.Length > 0)
            {
                texture.LoadImage(data);
                texture.Apply();
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"Failed: {e.Message}");
        }
    }

    void ProcessVideoFrames()
    {
        float frameInterval = 1f / videoFrequency;
        
        // 处理左眼视频帧
        leftFrameTimer += Time.deltaTime;
        if (leftFrameTimer >= frameInterval)
        {
            leftFrameTimer = 0f;
            
            byte[] frameData = null;
            lock (leftFrameLock)
            {
                if (leftFrameReady && leftVideoBuffer != null)
                {
                    frameData = new byte[leftVideoBuffer.Length];
                    Array.Copy(leftVideoBuffer, frameData, leftVideoBuffer.Length);
                    leftFrameReady = false;
                }
            }
            
            if (frameData != null)
            {
                receivedLeftTexture = leftTexture;
                UpdateTextureFromBytes(leftTexture, frameData);
            }
        }
        
        // 处理右眼视频帧
        rightFrameTimer += Time.deltaTime;
        if (rightFrameTimer >= frameInterval)
        {
            rightFrameTimer = 0f;
            
            byte[] frameData = null;
            lock (rightFrameLock)
            {
                if (rightFrameReady && rightVideoBuffer != null)
                {
                    frameData = new byte[rightVideoBuffer.Length];
                    Array.Copy(rightVideoBuffer, frameData, rightVideoBuffer.Length);
                    rightFrameReady = false;
                }
            }
            
            if (frameData != null)
            {
                receivedRightTexture = rightTexture;
                UpdateTextureFromBytes(rightTexture, frameData);
            }
        }
    }

    void OnDestroy()
    { 
        isRunning = false;
         
        if (leftVideoThread != null && leftVideoThread.IsAlive)
            leftVideoThread.Join(1000);
        if (rightVideoThread != null && rightVideoThread.IsAlive)
            rightVideoThread.Join(1000);
        if (statusReceiveThread != null && statusReceiveThread.IsAlive)
            statusReceiveThread.Join(1000);
         
        leftVideoClient?.Close();
        rightVideoClient?.Close();
        dataSendClient?.Close();
        statusReceiveClient?.Close();
         
        StopAllCoroutines();
    }
 
    IEnumerator ConvertLeftFrame()
    {
        while (true)
        {
            yield return new WaitForEndOfFrame(); 
        }
    }

    IEnumerator ConvertRightFrame()
    {
        while (true)
        {
            yield return new WaitForEndOfFrame(); 
        }
    }
 
    void Update()
    { 
        ProcessVideoFrames();
         
        MainThreadDispatcher.Instance.Update();
         
        dataTimer += Time.deltaTime;
        if (dataSendClient != null && isRunning && dataTimer >= 1f / dataFrequency)
        {
            dataTimer = 0f;
            OVRSkeleton.BoneId[] leftBoneIds = new OVRSkeleton.BoneId[]
            {
                OVRSkeleton.BoneId.Hand_Thumb0,
                OVRSkeleton.BoneId.Hand_Thumb1,
                OVRSkeleton.BoneId.Hand_Thumb2,
                OVRSkeleton.BoneId.Hand_Thumb3,
                OVRSkeleton.BoneId.Hand_Index1,
                OVRSkeleton.BoneId.Hand_Index2,
                OVRSkeleton.BoneId.Hand_Index3,
                OVRSkeleton.BoneId.Hand_Middle1,
                OVRSkeleton.BoneId.Hand_Middle2,
                OVRSkeleton.BoneId.Hand_Middle3,
                OVRSkeleton.BoneId.Hand_Ring1,
                OVRSkeleton.BoneId.Hand_Ring2,
                OVRSkeleton.BoneId.Hand_Ring3,
                OVRSkeleton.BoneId.Hand_Pinky0,
                OVRSkeleton.BoneId.Hand_Pinky1,
                OVRSkeleton.BoneId.Hand_Pinky2,
                OVRSkeleton.BoneId.Hand_Pinky3,
                OVRSkeleton.BoneId.Hand_WristRoot,
                OVRSkeleton.BoneId.Hand_ForearmStub,
                OVRSkeleton.BoneId.Hand_Start
            };
            OVRSkeleton.BoneId[] rightBoneIds = leftBoneIds;

            headsetData.timestamp = GetCurrentUnixTimestamp();
            headsetData.HPosition = headset.position;
            headsetData.HRotation = headset.rotation;
            headsetData.LPosition = leftController.position;
            headsetData.LRotation = leftController.rotation;
            headsetData.LThumbstick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, OVRInput.Controller.LTouch);
            headsetData.LIndexTrigger = OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, OVRInput.Controller.LTouch);
            headsetData.LHandTrigger = OVRInput.Get(OVRInput.Axis1D.PrimaryHandTrigger, OVRInput.Controller.LTouch);
            headsetData.LButtonOne = OVRInput.Get(OVRInput.Button.One, OVRInput.Controller.LTouch);
            headsetData.LButtonTwo = OVRInput.Get(OVRInput.Button.Two, OVRInput.Controller.LTouch);
            headsetData.LButtonThumbstick = OVRInput.Get(OVRInput.Button.PrimaryThumbstick, OVRInput.Controller.LTouch);
            headsetData.RPosition = rightController.position;
            headsetData.RRotation = rightController.rotation;
            headsetData.RThumbstick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, OVRInput.Controller.RTouch);
            headsetData.RIndexTrigger = OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, OVRInput.Controller.RTouch);
            headsetData.RHandTrigger = OVRInput.Get(OVRInput.Axis1D.PrimaryHandTrigger, OVRInput.Controller.RTouch);
            headsetData.RButtonOne = OVRInput.Get(OVRInput.Button.One, OVRInput.Controller.RTouch);
            headsetData.RButtonTwo = OVRInput.Get(OVRInput.Button.Two, OVRInput.Controller.RTouch);
            headsetData.RButtonThumbstick = OVRInput.Get(OVRInput.Button.PrimaryThumbstick, OVRInput.Controller.RTouch);
            
            for (int i = 0; i < 20; i++)
            {
            Transform lJoint = GetBoneTransform(leftSkeleton, leftBoneIds[i]);
            if (lJoint != null)
            {
            headsetData.LeftFingerPositions[i] = lJoint.position;
            headsetData.LeftFingerRotations[i] = lJoint.rotation;
            }

            Transform rJoint = GetBoneTransform(rightSkeleton, rightBoneIds[i]);
            if (rJoint != null)
            {
            headsetData.RightFingerPositions[i] = rJoint.position;
            headsetData.RightFingerRotations[i] = rJoint.rotation;
            }
            }
            
            try
            {
                string message = JsonUtility.ToJson(headsetData);
                byte[] data = System.Text.Encoding.UTF8.GetBytes(message);
                dataSendClient.Send(data, data.Length, serverEndPoint);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"数据发送失败: {e.Message}");
            }
        }    
 
        lock (dataChannelReceiveLock)
        {
            if (headOutOfSync)
            {
                headWarningText.text = "Head out of sync!";
            }
            else
            {
                headWarningText.text = "";
            }

            if (leftOutOfSync)
            {
                leftArmVisual.SetActive(true);
                leftArmVisual.transform.position = new Vector3(leftArmPosition.x, leftArmPosition.y, leftArmPosition.z);
                leftArmVisual.transform.rotation = new Quaternion(leftArmRotation.x, leftArmRotation.y, leftArmRotation.z, leftArmRotation.w);
            }
            else
            {
                leftArmVisual.SetActive(false);
            }

            if (rightOutOfSync)
            {
                rightArmVisual.SetActive(true);
                rightArmVisual.transform.position = new Vector3(rightArmPosition.x, rightArmPosition.y, rightArmPosition.z);
                rightArmVisual.transform.rotation = new Quaternion(rightArmRotation.x, rightArmRotation.y, rightArmRotation.z, rightArmRotation.w);
            }
            else
            {
                rightArmVisual.SetActive(false);
            }
        }
    }
}
 
public class MainThreadDispatcher
{
    private static MainThreadDispatcher _instance;
    private readonly Queue<Action> _executionQueue = new Queue<Action>();
    
    public static MainThreadDispatcher Instance
    {
        get
        {
            if (_instance == null)
                _instance = new MainThreadDispatcher();
            return _instance;
        }
    }

    public void Enqueue(Action action)
    {
        lock (_executionQueue)
        {
            _executionQueue.Enqueue(action);
        }
    }

    public void Update()
    {
        lock (_executionQueue)
        {
            while (_executionQueue.Count > 0)
            {
                _executionQueue.Dequeue().Invoke();
            }
        }
    }
}


//using HalconDotNet;
using HelixToolkit.Wpf;
using HslCommunication.Core.Net;
using LiveCharts.Configurations;
using LiveCharts.Wpf;
using MySqlX.XDevAPI.Common;
using OpenCvSharp;
using RAIVASCS.Common;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Serialization.Formatters.Binary;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Web.UI.WebControls;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Xml.Linq;
using System.Xml.Serialization;
using TCPIP;
using Wpf_Replace_halcon;
using InspectionImages = System.Collections.Generic.Dictionary<string, _3DLaserGlueInspection.SynchronizedList<System.Collections.Generic.Dictionary<long, OpenCvSharp.Mat>>>;

namespace _3DLaserGlueInspection
{
    public delegate void DispClearHWindowEventHandler();
    public delegate void DispImageHWindowEventHandler(BitmapImage img);
    public delegate void DispImageWithoutCloneHWindowEventHandler(BitmapImage img);
    public delegate TextBlock DispTextInImageHWindowEventHandler(string meg, System.Windows.Media.Color color, int imageX, int imageY, double fontSize = 12);
    public delegate TextBlock DispTextInWindowHWindowEventHandler(string meg, System.Windows.Media.Color color, int imageX, int imageY, double fontSize = 12);
    public delegate Polyline DispPolylineHWindowEventHandler(PointCollection points, System.Windows.Media.Color color, int StrokeThickness = 2);
    public delegate System.Windows.Shapes.Polygon DispPolygonHWindowEventHandler(PointCollection points, System.Windows.Media.Color color, string model, int StrokeThickness = 2);

    public delegate void Disp3DPointEventHandler_H(List<System.Windows.Media.Media3D.Point3D> points, System.Windows.Media.Color Color);

    public delegate void Disp3DPointEventHandler_V(List<double> Xs, List<double> Ys, List<double> Zs, List<double> colorScale);
    public delegate void Clear3DPointEventHandler();

    public delegate void RefreshPointsEventHandler();
    public delegate void RefreshOnEventHandler(int time, bool autoSize);
    public delegate void RefreshOFFEventHandler();

    /// <summary>
    /// 协调检测主流程、设备通讯、相机与图像显示，并向 MainModel 发布界面状态和运行日志。
    /// 主流程负责设备初始化、循环检测及退出清理；RunFinished 用于通知主窗口恢复设置入口。
    /// </summary>
    /// <remarks>同一实例只允许一个 MainRun 线程；设备和检测状态由主流程管理。日志文件通过 olock 串行写入，UI 记录由应用 Dispatcher 更新。</remarks>
    public partial class MainWindowModel : NotifyBase
    {
        // 当 initRun 中确定了相机参数数量时，通知 UI 调整列显示
        public event Action<int> CamCountChanged;

        /// <summary>主流程退出清理的 finally 结束时同步通知；订阅方负责切换到 UI 线程，不应阻塞或抛出异常。</summary>
        public event Action RunFinished;

        public MainModel mainModel { get; set; } = new MainModel();

        public event DispImageHWindowEventHandler DispImageHWindowNumericalModelDiagramEvent;
        public event DispPolylineHWindowEventHandler DispPolylineHWindowNumericalModelDiagramEvent;

        /// <summary>本轮已绘制的二维结果点及其检测段和采集帧索引，索引均从零开始。</summary>
        /// <remarks>只在 UI 线程写入和读取，与界面上的结果标记一起追加；产品切换或清理时清空。</remarks>
        private readonly List<(System.Windows.Point Position, (int SegmentIndex, int ImageIndex) Item)> trajectoryFrames
            = new List<(System.Windows.Point Position, (int SegmentIndex, int ImageIndex) Item)>();

        /// <summary>提供当前二维图上的可点选结果；仅供 UI 线程按图像坐标查询。</summary>
        internal IReadOnlyList<(System.Windows.Point Position, (int SegmentIndex, int ImageIndex) Item)> TrajectoryFrames => trajectoryFrames;

        public event DispClearHWindowEventHandler DispClearHWindowControlEvent;
        public event DispImageWithoutCloneHWindowEventHandler DispImageWithoutCloneHWindowControlEvent;
        public event DispTextInImageHWindowEventHandler DispTextInImageHWindowControlEvent;
        public event DispTextInWindowHWindowEventHandler DispTextInWindowHWindowControlEvent;
        public event DispPolylineHWindowEventHandler DispPolylinejHWindowControlEvent;
        public event DispPolygonHWindowEventHandler DispPolygonjHWindowControlEvent;

        public event Disp3DPointEventHandler_V Disp3DPointControlEvent;
        public event Clear3DPointEventHandler Clear3DPointControlEvent;
        public event RefreshPointsEventHandler RefreshPointsEvent;
        public event RefreshOnEventHandler RefreshOnEvent;
        public event RefreshOFFEventHandler RefreshOFFEvent;


        Dictionary<string, string> labelColorEnum = new Dictionary<string, string>{
            { "gray", "Gray" },
            { "green", "LightGreen" },
            { "red", "Red" }
        };

        public enum LogType
        {
            normal = 0,
            ok = 1,
            ng = 2,
            warn = 3,
        };

        public bool stop = true;
        private readonly object runLogLock = new object();
        private string currentRunID = null;

        CarNameIdSet cars = new CarNameIdSet();

        //数据库
        wSql sql = null;
        bool sqlEnable = false;


        //当前车型
        public Car car;

        CamParams Params = new CamParams();
        Dictionary<string, Cam> cams = new Dictionary<string, Cam>();
        //Vision vision = new Vision();
        //JAKARobot robot = new JAKARobot();
        //FanucRobot robot = new FanucRobot();
        //机器人通讯，获取坐标
        public IRobot robot ;
        public RobotType robotType = RobotType.KukaRobot;

        //plc通讯，获取VIN码
        public IHsl plc ;
        public PlcType plcType = PlcType.ToyotaPlc;

        public bool isUsePLC = false;

        public RobotConnectType robotConnectType = RobotConnectType.TCPIP;
        // 空跑模式
        public bool isDemoMode = false;

        // 手动输入VIN模式
        public bool isHandVIN = false;
        public string handVIN = "";

        public MainWindowModel()
        {
            LoadCommunicationTypes();
        }

        private void LoadCommunicationTypes()
        {
            string configPath = System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "Data",
                "Other.xml");

            if (!File.Exists(configPath))
            {
                return;
            }

            try
            {
                XElement root = XDocument.Load(configPath).Root;
                if (root == null)
                {
                    return;
                }

                string robotTypeValue = root.Element("robotType")?.Value?.Trim();
                RobotType parsedRobotType;
                if (Enum.TryParse(robotTypeValue, true, out parsedRobotType)
                    && Enum.IsDefined(typeof(RobotType), parsedRobotType))
                {
                    robotType = parsedRobotType;
                }

                string plcTypeValue = root.Element("plcType")?.Value?.Trim();
                PlcType parsedPlcType;
                if (Enum.TryParse(plcTypeValue, true, out parsedPlcType)
                    && Enum.IsDefined(typeof(PlcType), parsedPlcType))
                {
                    plcType = parsedPlcType;
                }
                
                bool isUsePLCValue= bool.Parse(root.Element("isUsePLC").Value);
                isUsePLC = isUsePLCValue;

                robotConnectType = (RobotConnectType)Enum.Parse(typeof(RobotConnectType), root.Element("RobotConnectType").Value);

            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to read communication type configuration: {configPath}\r\n{ex}");
            }
        }




        //仿真通讯，获取io信号
        //Mmf mmf = new Mmf();
        //ISignal io;
        public Dictionary<string, Setting> sets = new Dictionary<string, Setting>();

        object olockDataGridViewImageList = new object();
        Stopwatch watch = new Stopwatch();
        /// <summary>本次检测各相机、各段的临时起点偏移；只有匹配成功或未定义起点时才写入。</summary>
        private readonly ConcurrentDictionary<long, int> runtimeImageParameterOffsets = new ConcurrentDictionary<long, int>();

        /// <summary>将相机编号和检测段打包成值类型键，避免逐帧读取偏移时分配字符串。</summary>
        /// <param name="cameraKey">既有相机键 Cam1 至 Cam4，须由已校验的相机配置提供。</param>
        /// <param name="segmentIndex">从零开始的检测段索引，须为非负数。</param>
        /// <returns>高位保存检测段、低位保存相机索引的唯一键。</returns>
        private static long GetRuntimeAlignmentKey(string cameraKey, int segmentIndex)
        {
            return ((long)segmentIndex << 32) | (uint)(cameraKey[3] - '1');
        }

        /// <summary>按相机与检测段的临时偏移，将实际采集 ID 换算为固定参数 ID。</summary>
        /// <param name="cameraKey">相机键，例如 Cam1。</param>
        /// <param name="segmentIndex">从零开始的检测段索引。</param>
        /// <param name="imageId">从零开始的本段实际采集图片 ID。</param>
        /// <param name="parameterCount">当前相机在该段可用的参数数量。</param>
        /// <returns>有效参数 ID；起点尚未匹配或超出参数范围时为 -1。</returns>
        /// <remarks>处理线程和主界面共用并发字典，使检测与结果绘制读取同一帧参数；不修改车型配置。</remarks>
        internal int GetRuntimeParameterId(string cameraKey, int segmentIndex, int imageId, int parameterCount)
        {
            if (fusionParameters.TryGetValue((cameraKey, segmentIndex, imageId), out int aligned))
                return aligned < parameterCount ? aligned : -1;
            int? offset = runtimeImageParameterOffsets.TryGetValue(GetRuntimeAlignmentKey(cameraKey, segmentIndex), out int value) ? value : (int?)null;
            return ImageParameterAlignment.GetParameterId(imageId, offset, parameterCount);
        }
        bool bRobotRun = true;//控制机器人线程是否运行


        Dictionary<string, SynchronizedList<Dictionary<long, Wpf_Replace_halcon.PoseParameters>>> CamCenter3DPoseDict = 
            new Dictionary<string, SynchronizedList<Dictionary<long, Wpf_Replace_halcon.PoseParameters>>>();//相机中心位姿（眼在手上时是相对机器人坐标系，眼在手外时是相对于产品坐标系）  相机-分段-时间-机器位姿

        SynchronizedList<long> robotPoseKeys = new SynchronizedList<long>();
        SynchronizedList<Wpf_Replace_halcon.PoseParameters> robotPoseValues = new SynchronizedList<Wpf_Replace_halcon.PoseParameters>();
        Task taskRobot = null;

        public Dictionary<string, SynchronizedList<SynchronizedList<long>>> ImageKeys = new Dictionary<string, SynchronizedList<SynchronizedList<long>>>();//指示拍照位置
        /// <summary>检测主线程持有的原图，依次按相机、分段和时间键索引；入队时将整批移交并换用空集合。</summary>
        private InspectionImages Images = new InspectionImages();
        /// <summary>保护待存批次、后台任务和移交操作；编码、文件写入和日志在锁外完成。</summary>
        private readonly object imageSaveLock = new object();
        /// <summary>按检测完成顺序保存的产品批次；每个批次独占其图像与位姿集合。</summary>
        private readonly Queue<InspectionImageSaveBatch> imageSaveQueue = new Queue<InspectionImageSaveBatch>();
        /// <summary>各相机并发提交的本轮 NG 帧定位，开始下一轮时更换实例并清空界面列表。</summary>
        private ConcurrentQueue<NgImageResultRecord> currentNgImages = new ConcurrentQueue<NgImageResultRecord>();
        /// <summary>当前唯一的队列处理任务；队列排空且处理完毕时在锁内置空。</summary>
        private Task imageSaveWorker;
        SynchronizedList<int> dataGridViewImageListRowsStartPoint = new SynchronizedList<int>();
        Dictionary<string, SynchronizedList<Dictionary<long, Wpf_Replace_halcon.PoseParameters>>> Robot3DPose = new Dictionary<string, SynchronizedList<Dictionary<long, Wpf_Replace_halcon.PoseParameters>>>();//相机-分段-时间-机器位姿

        Dictionary<string, SynchronizedList<Dictionary<long,Point3D>>> ResultCenter3DPoint = new Dictionary<string, SynchronizedList<Dictionary<long, Point3D>>>(); //相机-分段-时间-涂漆中点坐标

        Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>> Point3DXs = new Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>>();//相机-分段-时间-图片数据
        Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>> Point3DYs = new Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>>();
        Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>> Point3DZs = new Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>>();

        Dictionary<string, SynchronizedList<Dictionary<long, double>>> glueVols = new Dictionary<string, SynchronizedList<Dictionary<long, double>>>(); //体积结果 //相机-分段-时间-体积结果

        public Dictionary<string, SynchronizedList<Dictionary<long, Mat>>> outLineDict = new Dictionary<string, SynchronizedList<Dictionary<long, Mat>>>();
        public Dictionary<string, SynchronizedList<Dictionary<long, Mat>>> glueRegionDict = new Dictionary<string, SynchronizedList<Dictionary<long, Mat>>>();
        public Dictionary<string, SynchronizedList<Dictionary<long, Mat>>> glueSmallRectRegionDict = new Dictionary<string, SynchronizedList<Dictionary<long, Mat>>>();
        public Dictionary<string, SynchronizedList<Dictionary<long, Data>>> glueDataDict = new Dictionary<string, SynchronizedList<Dictionary<long, Data>>>();
        public Dictionary<string, SynchronizedList<Dictionary<long, BResult>>> glueResultDict = new Dictionary<string, SynchronizedList<Dictionary<long, BResult>>>();

        public Dictionary<string, SynchronizedList<Dictionary<long, System.Windows.Point>>> glue2DCheckPoint = new Dictionary<string, SynchronizedList<Dictionary<long, System.Windows.Point>>>();


        public Dictionary<string, SynchronizedList<System.Windows.Size>> displaySize = new Dictionary<string, SynchronizedList<System.Windows.Size>>();

        Dictionary<string, Task> tasks = new Dictionary<string, Task>();//相机-处理任务


        // 胶长检测结果
        Dictionary<string, SynchronizedList<int>> glueLenthResultStartIDDict = new Dictionary<string, SynchronizedList<int>>();
        Dictionary<string, SynchronizedList<int>> glueLenthResultEndIDDict = new Dictionary<string, SynchronizedList<int>>();
        Dictionary<string, SynchronizedList<PoseParameters>> glueLenthResultStartPoseDict = new Dictionary<string, SynchronizedList<PoseParameters>>();
        Dictionary<string, SynchronizedList<PoseParameters>> glueLenthResultEndPoseDict = new Dictionary<string, SynchronizedList<PoseParameters>>();
        Dictionary<string, SynchronizedList<double>> glueLenthDict = new Dictionary<string, SynchronizedList<double>>();

        // 2d 结果显示点
        public System.Windows.Shapes.Polygon showCheckPoint = new System.Windows.Shapes.Polygon();

        Task taskShow2D = null;

        Task taskPoint3D = null;
        Task taskShow3D = null;

        int indexImageCut = -1;//指示正在图像采集段数

        int displayIntervalID = 4;

        public Dictionary<string, int> indexImageCutProcessDict = new Dictionary<string, int>(); // 表示正在图像处理的段数,用于图像处理
        public Dictionary<string, int> indexResultShowDict = new Dictionary<string, int>(); // 表示正在图像处理的段数,用于图像处理


        bool partResult = true;    //段的结果
        bool totalResult = true;    //总的结果

        public bool simulation = false;

        public string simulationPath = "";


     



        private void SetCurrentRunID(string VIN)
        {
            lock (runLogLock)
            {
                currentRunID = VIN;
            }
        }

        private void ClearCurrentRunID()
        {
            lock (runLogLock)
            {
                currentRunID = null;
            }
        }
        /// <summary>
        /// 加载检测与设备参数，连接机器人、PLC 和相机，并在停止请求前循环执行产品识别、采集、检测及结果输出。
        /// 收到切换作业信号时点亮指示灯，收到开始信号 OFF 或进入退出清理时将灯置灰。
        /// 退出时撤销 Ready、关闭通讯和相机，恢复运行显示，并在清理的 finally 中发出 RunFinished 通知。
        /// </summary>
        /// <remarks>
        /// 由主窗口创建的独立线程调用，同一实例不可重入；通过 stop 请求结束，设备和当前检测状态在整个任务期间由本流程管理。
        /// 检测循环将原图和位姿整批移交给后台队列后继续；仅退出检测主流程时等待待存批次结束，再通知窗口运行结束。
        /// 每个相机按当前帧联合裁剪提取胶轮廓和原图基准点。轮廓和基准线使用同一投影夹角进行尺寸补偿，角度无效时使用原始尺寸。
        /// 检测异常按现有逻辑写入日志；清理或通知中的异常仍可能向调用线程传播，RunFinished 不代表所有设备均已成功关闭。
        /// </remarks>
        public void MainRun()
        {
            ClearCurrentRunID();
            try
            {
                //if (simulation)
                //{
                //    io = mmf;
                //}
                //else
                //{
                //    io = robot;
                //}

                //加载参数
                #region 加载参数
                if (Params.Load())
                {
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.CameraParametersLoadedSuccessfully);
                }
                else
                {
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.CameraParameterLoadingFailed + Params.ErrMsg, LogType.ng);
                    return;
                }
                if (cars.Load())
                {
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ProductConfigurationParametersLoadedSuccessfully);
                    foreach (var oldSetting in sets.Values)
                    {
                        oldSetting?.Dispose();
                    }
                    sets.Clear();
                    bool bLoad = true;
                    foreach (var item in cars.Cars.Values)
                    {
                        Setting set = new Setting(item.Name);
                        if (set.Load())
                        {
                            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ProductParameters + " " + item.Name + " " + _3DLaserGlueInspection.Resources.LanguageDict.LoadingSuccessful);
                        }
                        else
                        {
                            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ProductParameters + " " + item.Name + " " + _3DLaserGlueInspection.Resources.LanguageDict.LoadingFailed + set.ErrMsg, LogType.ng);
                            bLoad = false;
                        }
                        sets.Add(item.Name, set);
                    }
                    if (!bLoad)
                    {
                        return;
                    }
                }
                else
                {
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ProductConfigurationParameterLoadingFailed + cars.ErrMsg, LogType.ng);
                    return;
                }
                if (robot.Load())
                {
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.RobotParametersLoadedSuccessfully);
                }
                else
                {
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.RobotParameterLoadingFailed + robot.ErrMsg, LogType.ng);
                    return;
                }

                if (plc.Load())
                {
                    ShowMessage("PLC参数读取成功");
                }
                else
                {
                    ShowMessage("PLC参数读取失败", LogType.ng);
                    return;
                }
                //if (io.Load())
                //{
                //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.IO参数加载成功"));
                //}
                //else
                //{
                //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.IOParameterLoadingFailed + io.ErrMsg, LogType.ng);
                //    return;
                //}

                //数据库初始化
                if (!sqlEnable)
                {
                    try
                    {
                        sql = new wSql("127.0.0.1", "admin", "admin", "raivasgb");
                        sql.Open();
                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.DatabaseConnectionTestSuccessful);
                        sql.Close();
                        sqlEnable = true;
                    }
                    catch (Exception ex)
                    {
                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.DatabaseConnectionTestFailed + ex.Message, LogType.warn);
                        sqlEnable = false;
                    }
                }


                #endregion

                //连接设备
                #region 连接设备
                if (!simulation)
                {
                    if (robot.Open())
                    {
                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.RobotSuccessfullyConnected);

                        mainModel.robotCommunicationLabelColorControl = labelColorEnum["green"];
                    }
                    else
                    {
                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.RobotConnectionFailed + robot.ErrMsg, LogType.ng);

                        mainModel.robotCommunicationLabelColorControl = labelColorEnum["red"];

                        return;
                    }
                }
                ShowMessage("开始PLC连接");

                if (isUsePLC)
                {
                    if (plc.Open())
                    {
                        ShowMessage("PLC连接成功");
                    }
                    else
                    {
                        ShowMessage("PLC连接失败" + plc.ErrMsg, LogType.ng);
                        return;
                    }
                }
                ShowMessage("完成PLC连接");


                //if (io.Open())
                //{
                //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.IO连接成功"));
                //}
                //else
                //{
                //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.IO连接Failed + io.ErrMsg, LogType.ng);
                //    return;
                //}
                #endregion

                mainModel.softwareRunLabelColorControl = labelColorEnum["green"];
                //初始化
                ShowMessage("机器人信号初始化");

                switch (robotType)
                {
                    case RobotType.KukaRobot:
                        ((KukaRobot)robot).resetSignal();
                        break;
                    case RobotType.KawasakiRobot:

                        ((KawasakiRobot)robot).resetSignal();
                        break;
                }


                while (!stop)
                {
                    ClearCurrentRunID();
                   

                    if (!robot.Write(DO.Running, false)) return;
                    if (!robot.Write(DO.Triggering, false)) return;
                    if (!robot.Write(DO.ChangeOK, false)) return;

                    ShowMessage("机器人信号初始化完成");


                    //输出准备号好
                    if (!robot.Write(DO.Ready, true)) return;

                    totalResult = true;


                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.OutputReadySignal);

                    //等待切换车型信号
                    ShowMessage("等待切换车型信号");
                    while (true)
                    {
                        bool val;
                        if (robot.Read(DI.Change, out val))
                        {
                            if (val == true)
                            {
                                break;
                            }
                        }
                        else
                        {
                            ShowMessage("读取信号失败："+robot.ErrMsg, LogType.warn);
                            ShowMessage("重新读取切换车型信号");

                            if (robot.Read(DI.Change, out val))
                            {
                                if (val == true)
                                {
                                    break;
                                }
                            }
                            else
                            {
                                ShowMessage("读取信号失败：" + robot.ErrMsg, LogType.warn);
                                return;
                            }
                        }
                        Thread.Sleep(60);
                        if (stop) return;

                    }

                    mainModel.jobSwitchLabelColorControl = labelColorEnum["green"];
                    ShowMessage("收到切换车型信号");

                    // 复位
                    if (!robot.Write(DO.TotalResultOK, false)) return;
                    if (!robot.Write(DO.TotalResultNG, false)) return;
                    //收到信号后，就立刻恢复状态
                    switch (robotType)
                    {
                        case RobotType.KukaRobot:
                            ((KukaRobot)robot).resetSignal();
                            break;
                        case RobotType.KawasakiRobot:

                            ((KawasakiRobot)robot).resetSignal();
                            break;
                    }

                    ushort ID;
                    //Car car;
                    DateTime dateTime;
                    Dictionary<string, CamParam> camParam;
                    Setting set;
                    //读取plc VIN码
                    string inVIN;

                    bool rt = initRun(out ID, out car, out inVIN, out dateTime, out camParam, out set);

                    //回复切换完成信号

                    if (rt)
                    {
                        if (!robot.Write(DO.ChangeOK, true)) return;
                        if (!robot.Write(DO.ReturnCarNumber, ID)) return;

                        //SocketSend(0);

                    }
                    else
                    {
                        if (!robot.Write(DO.ChangeOK, false)) return;
                        //SocketSend(-1);
                        return;
                    }

                    //等待开始信号
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.WaitingForTheStartSignal);
                    while (true)
                    {
                        bool val;
                        if (robot.Read(DI.Start, out val))
                        {
                            if (val == true)
                            {
                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedStartSignal);
                                break;
                            }
                        }
                        else
                        {
                            ShowMessage(robot.ErrMsg, LogType.warn);
                            return;
                        }
                        Thread.Sleep(60);
                        if (stop) return;

                    }
                    // 回复信号
                    if (robotType == RobotType.KukaRobot && robotConnectType == RobotConnectType.TCPIP)
                    {
                        if (!robot.Write(DO.TotalResultOK, true)) return;
                    }

                    //回复开始ON信号
                    if (rt)
                    {
                        if (!robot.Write(DO.Running, true)) return;

                        //SocketSend(0);

                    }
                    else
                    {
                        if (!robot.Write(DO.Running, false)) return;
                        //SocketSend(-1);
                        return;
                    }

                    if (stop) return;

                    // 保存姿态文件时也按当前车型的相机类型决定是否写入 R7。
                    if (!Params.CamHandEyeType.TryGetValue(car.CamParamName, out CameraHandEyeType mainRunHandEyeType))
                    {
                        ShowMessage("The hand-eye type of the current camera is missing.", LogType.ng);
                        return;
                    }
                    bool currentCameraIsSevenAxis = mainRunHandEyeType == CameraHandEyeType.SevenAxis;
                    bool bAbort = false;

                    //启动采集任务
                    while (true)
                    {

                        if (!robot.Write(DO.Triggering, false)) return;

                        bool bEnd = false;
                        //等触发信号ON
                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.WaitingForTriggerSignalOn);
                        while (true)
                        {
                            if (stop)
                            {
                                return;
                            }

                            bool val;

                            if (robot.Read(DI.PGON, out val))
                            {
                                if (val == true)
                                {
                                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedTriggerSignalOn);
                                    break;
                                }
                            }
                            else
                            {
                                ShowMessage(robot.ErrMsg, LogType.warn);
                                return;
                            }

                            if (robot.Read(DI.END, out val))
                            {
                                if (val == true)
                                {
                                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedEndSignalExitThePhotoLoop, LogType.warn);
                                    bEnd = true;
                                    break;
                                }
                            }
                            else
                            {
                                ShowMessage(robot.ErrMsg, LogType.warn);
                                return;
                            }

                            if (robot.Read(DI.Abort, out val))
                            {
                                if (val == true)
                                {
                                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedAbortSignalProcessRestarts, LogType.warn);
                                    bAbort = true;
                                    break;
                                }
                            }
                            else
                            {
                                ShowMessage(robot.ErrMsg, LogType.warn);
                                return;
                            }

                            //if (isPGON)
                            //{
                            //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedTriggerSignalOn);
                            //    break;
                            //}
                            //if (isEND)
                            //{
                            //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedEndSignalExitThePhotoLoop, LogType.warn);
                            //    bEnd = true;
                            //    break;
                            //}
                            //if (isAbort)
                            //{
                            //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedAbortSignalProcessRestarts, LogType.warn);
                            //    bAbort = true;
                            //    break;
                            //}
                            Thread.Sleep(1);
                        }
                        if (bEnd) break;
                        if (bAbort) break;

                        // 回复信号
                        if (robotType == RobotType.KukaRobot && robotConnectType == RobotConnectType.TCPIP)
                        {
                            if (!robot.Write(DO.TotalResultOK, true)) return;
                        }
                        //回复触发ON信号
                        //收到信号后，就立刻恢复状态
                        switch (robotType)
                        {
                            case RobotType.KukaRobot:
                                ((KukaRobot)robot).resetSignal();
                                break;
                            case RobotType.KawasakiRobot:

                                ((KawasakiRobot)robot).resetSignal();
                                break;
                        }
                        //SocketSend(0);
                        // 复位
                        if (!robot.Write(DO.PartResultOK, false)) return;
                        if (!robot.Write(DO.PartResultNG, false)) return;

                        if (!robot.Write(DO.Triggering, true)) return;


                        bool bTriggering = true;
                        // 停止采集后封住真实相机回调的写入入口，再允许当前批次进入保存队列。
                        var captureGate = new object();
                        int captureSegment = indexImageCut + 1;
                        bool captureFusion = set.CutSets[captureSegment].UseLaserSectionFusion;
                        var fusionReplayTasks = new List<Task>();
                        //int 起点 = dataGridViewImageList.Rows.Count;
                        int startPoint = mainModel.ImageResultRecords.Count;
                        dataGridViewImageListRowsStartPoint.Add(startPoint);
                        //拍照
                        foreach (var item in camParam)
                        {
                            if (item.Value.Enable)
                            {
                                var dictImageKey = new SynchronizedList<long>();
                                ImageKeys[item.Key].Add(dictImageKey);
                                var dictImage = new Dictionary<long, Mat>(new Dictionary<long, Mat>());
                                Images[item.Key].Add(dictImage);

                                var dictRobotPose = new Dictionary<long, PoseParameters>();
                                Robot3DPose[item.Key].Add(dictRobotPose);

                                var dictCamCenter3DPose = new Dictionary<long, PoseParameters>();
                                CamCenter3DPoseDict[item.Key].Add(dictCamCenter3DPose);

                                var dictResultCenter3DPoint = new Dictionary<long, Point3D>();
                                ResultCenter3DPoint[item.Key].Add(dictResultCenter3DPoint);


                                var dictX = new Dictionary<long, List<double>>();
                                Point3DXs[item.Key].Add(dictX);
                                var dictY = new Dictionary<long, List<double>>();
                                Point3DYs[item.Key].Add(dictY);
                                var dictZ = new Dictionary<long, List<double>>();
                                Point3DZs[item.Key].Add(dictZ);

                                var dictV = new Dictionary<long, double>();
                                glueVols[item.Key].Add(dictV);


                                var dictXLD = new Dictionary<long, Mat>();
                                outLineDict[item.Key].Add(dictXLD);
                                var dictRegion = new Dictionary<long, Mat>();
                                glueRegionDict[item.Key].Add(dictRegion);
                                var dictRegionRectangle2 = new Dictionary<long, Mat>();
                                glueSmallRectRegionDict[item.Key].Add(dictRegionRectangle2);
                                var dictData = new Dictionary<long, Data>();
                                glueDataDict[item.Key].Add(dictData);
                                var dictResult = new Dictionary<long, BResult>();
                                glueResultDict[item.Key].Add(dictResult);

                                var dict2DCheckPoint = new Dictionary<long, System.Windows.Point>();
                                glue2DCheckPoint[item.Key].Add(dict2DCheckPoint);



                                var glueLenth = -1;
                                glueLenthDict[item.Key].Add(glueLenth);
                                var glueLenthResultEndID = -1;
                                glueLenthResultEndIDDict[item.Key].Add(glueLenthResultEndID);
                                var glueLenthResultEnd = new PoseParameters();
                                glueLenthResultEndPoseDict[item.Key].Add(glueLenthResultEnd);

                                var glueLenthResultStartID = -1;
                                glueLenthResultStartIDDict[item.Key].Add(glueLenthResultStartID);
                                var glueLenthResultStart = new PoseParameters();
                                glueLenthResultStartPoseDict[item.Key].Add(glueLenthResultStart);



                                var cam = cams[item.Value.CamName];
                                int segmentIndex = indexImageCut + 1;
                                int captureCameraIndex = int.Parse(item.Key.Substring(3)) - 1;
                                var captureReferences = set.CutSets[segmentIndex].ImageStartReferences;
                                bool alignCapture = captureFusion || (captureReferences != null && captureCameraIndex < captureReferences.Length
                                    && captureReferences[captureCameraIndex] != null);
                                bool CamEnabled = item.Key == "Cam1" ? set.CutSets[segmentIndex].CamEnabled[0] :
                                    item.Key == "Cam2" ? set.CutSets[segmentIndex].CamEnabled[1] :
                                    item.Key == "Cam3" ? set.CutSets[segmentIndex].CamEnabled[2] :
                                    set.CutSets[segmentIndex].CamEnabled[3];
                                displaySize[item.Key].Add(new System.Windows.Size(set.CutSets[segmentIndex].ShowWidth, set.CutSets[segmentIndex].ShowHeight));
                                if (CamEnabled || (captureFusion && captureCameraIndex == 0))
                                {
                                    if (!simulation)
                                    {
                                        bool flag = cam.KeepShot(new Action<Mat>(image =>
                                        {
                                            long key = watch.ElapsedTicks;
                                            lock (captureGate)
                                            {
                                                // 已定义起点时按原有段结束信号停止采集，避免前置帧占满参数数量后截掉尾部。
                                                if (bTriggering && (alignCapture || dictImageKey.Count < set.CutSets[segmentIndex].ImageNum))
                                                {
                                                    //先更新界面，要不容易出现更新慢而结果显示出问题
                                                    var dictImageKeyCount = dictImageKey.Count + 1;
                                                    if (!captureFusion || captureCameraIndex == 0)
                                                        System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                                                    {
                                                        lock (olockDataGridViewImageList)
                                                        {
                                                            if (mainModel.ImageResultRecords.Count - startPoint < dictImageKeyCount)
                                                            {
                                                                do
                                                                {
                                                                    ImageResultRecord imageResultRecord = new ImageResultRecord();

                                                                    switch (item.Key)
                                                                    {
                                                                        case "Cam1":
                                                                            imageResultRecord.Cam1 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                            break;
                                                                        case "Cam2":
                                                                            imageResultRecord.Cam2 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                            break;
                                                                        case "Cam3":
                                                                            imageResultRecord.Cam3 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                            break;
                                                                        case "Cam4":
                                                                            imageResultRecord.Cam4 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                            break;

                                                                        default:
                                                                            break;
                                                                    }
                                                                    mainModel.ImageResultRecords.Add(imageResultRecord);
                                                                    //Application.Current.Dispatcher.Invoke(() =>
                                                                    //{
                                                                    //    mainModel.ImageResultRecords.Add(imageResultRecord);
                                                                    //});
                                                                }
                                                                while (mainModel.ImageResultRecords.Count - startPoint < dictImageKeyCount);
                                                            }
                                                            else
                                                            {
                                                                switch (item.Key)
                                                                {
                                                                    case "Cam1":
                                                                        //Application.Current.Dispatcher.Invoke(() =>
                                                                        //{
                                                                        mainModel.ImageResultRecords[startPoint + dictImageKeyCount - 1].Cam1 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                        //});
                                                                        break;
                                                                    case "Cam2":
                                                                        //Application.Current.Dispatcher.Invoke(() =>
                                                                        //{
                                                                        mainModel.ImageResultRecords[startPoint + dictImageKeyCount - 1].Cam2 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                        //});
                                                                        break;
                                                                    case "Cam3":
                                                                        //Application.Current.Dispatcher.Invoke(() =>
                                                                        //{
                                                                        mainModel.ImageResultRecords[startPoint + dictImageKeyCount - 1].Cam3 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                        //});
                                                                        break;
                                                                    case "Cam4":
                                                                        //Application.Current.Dispatcher.Invoke(() =>
                                                                        //{
                                                                        mainModel.ImageResultRecords[startPoint + dictImageKeyCount - 1].Cam4 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                        //});
                                                                        break;

                                                                    default:
                                                                        break;
                                                                }
                                                            }
                                                        }
                                                    }));


                                                    //再添加图片到队列
                                                    lock (dictImage) dictImage.Add(key, image);
                                                    dictImageKey.Add(key);
                                                    image = null;


                                                    double fps = dictImageKey.Count * 1000.0 * 1000.0 / key;
                                                    //Console.WriteLine("fps:{0}", fps);


                                                }
                                                else
                                                {
                                                    // 采集已结束或达到本段帧数上限，释放未进入检测集合的图像。
                                                    image?.Dispose();
                                                }
                                            }
                                        }));
                                        if (flag)
                                        {
                                            ShowMessage(item.Key);
                                            //相机1要软触发启动
                                            if (item.Key == "Cam1")
                                            {
                                                bool rt2 = cam.TriggerSoftwareExecute();
                                                if (rt2)
                                                {
                                                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + item.Key + ":" + item.Value.CamName + _3DLaserGlueInspection.Resources.LanguageDict.SoftwareTriggerSuccess);
                                                }
                                                else
                                                {
                                                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + item.Key + ":" + item.Value.CamName + _3DLaserGlueInspection.Resources.LanguageDict.SoftwareTriggerSuccess);
                                                }

                                            }
                                            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + item.Key + ":" + item.Value.CamName + _3DLaserGlueInspection.Resources.LanguageDict.StartingContinuousCollectionSuccessfully);
                                        }
                                        else
                                        {
                                            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + item.Key + ":" + item.Value.CamName + _3DLaserGlueInspection.Resources.LanguageDict.StartingContinuousCollectionFailed + cams[item.Value.CamName].ErrMsg, LogType.ng);
                                        }
                                    }
                                    else
                                    {
                                        string path = $"{simulationPath}\\{segmentIndex}\\{item.Key}";
                                        if (Directory.Exists(path))
                                        {
                                            Task replayTask = Task.Run(() =>
                                            {
                                                var filePaths = Directory.GetFiles(path, "*.png").OrderBy(n => n).ToArray();
                                                for (int i = 0; i < filePaths.Length; i++)
                                                {
                                                    if (long.TryParse(System.IO.Path.GetFileNameWithoutExtension(filePaths[i]), out long key))
                                                    {
                                                        if (alignCapture || dictImageKey.Count < set.CutSets[segmentIndex].ImageNum)
                                                        {
                                                            try
                                                            {
                                                                Mat image = new Mat(filePaths[i], ImreadModes.Unchanged);

                                                                //先更新界面，要不容易出现更新慢而结果显示出问题
                                                                var dictImageKeyCount = dictImageKey.Count + 1;
                                                                if (!captureFusion || captureCameraIndex == 0)
                                                                    System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                                                                {

                                                                    lock (olockDataGridViewImageList)
                                                                    {
                                                                        if (mainModel.ImageResultRecords.Count - startPoint < dictImageKeyCount)
                                                                        {
                                                                            do
                                                                            {
                                                                                ImageResultRecord imageResultRecord = new ImageResultRecord();

                                                                                switch (item.Key)
                                                                                {
                                                                                    case "Cam1":
                                                                                        imageResultRecord.Cam1 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                                        break;
                                                                                    case "Cam2":
                                                                                        imageResultRecord.Cam2 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                                        break;
                                                                                    case "Cam3":
                                                                                        imageResultRecord.Cam3 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                                        break;
                                                                                    case "Cam4":
                                                                                        imageResultRecord.Cam4 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                                        break;

                                                                                    default:
                                                                                        break;
                                                                                }
                                                                                mainModel.ImageResultRecords.Add(imageResultRecord);
                                                                                //Application.Current.Dispatcher.Invoke(() =>
                                                                                //{
                                                                                //    mainModel.ImageResultRecords.Add(imageResultRecord);
                                                                                //});
                                                                            }
                                                                            while (mainModel.ImageResultRecords.Count - startPoint < dictImageKeyCount);
                                                                        }
                                                                        else
                                                                        {
                                                                            switch (item.Key)
                                                                            {
                                                                                case "Cam1":
                                                                                    //Application.Current.Dispatcher.Invoke(() =>
                                                                                    //{
                                                                                    mainModel.ImageResultRecords[startPoint + dictImageKeyCount - 1].Cam1 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                                    //});
                                                                                    break;
                                                                                case "Cam2":
                                                                                    //Application.Current.Dispatcher.Invoke(() =>
                                                                                    //{
                                                                                    mainModel.ImageResultRecords[startPoint + dictImageKeyCount - 1].Cam2 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                                    //});
                                                                                    break;
                                                                                case "Cam3":
                                                                                    //Application.Current.Dispatcher.Invoke(() =>
                                                                                    //{
                                                                                    mainModel.ImageResultRecords[startPoint + dictImageKeyCount - 1].Cam3 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                                    //});
                                                                                    break;
                                                                                case "Cam4":
                                                                                    //Application.Current.Dispatcher.Invoke(() =>
                                                                                    //{
                                                                                    mainModel.ImageResultRecords[startPoint + dictImageKeyCount - 1].Cam4 = $"{segmentIndex}:{dictImageKeyCount - 1}";
                                                                                    //});
                                                                                    break;

                                                                                default:
                                                                                    break;
                                                                            }
                                                                        }
                                                                    }

                                                                }));


                                                                //再添加图片到队列
                                                                lock (captureGate)
                                                                {
                                                                    if (captureFusion && (!bTriggering || stop))
                                                                    {
                                                                        image.Dispose();
                                                                        break;
                                                                    }
                                                                    lock (dictImage) dictImage.Add(key, image);
                                                                    dictImageKey.Add(key);
                                                                    image = null;
                                                                }


                                                            }
                                                            catch (Exception ex)
                                                            {
                                                            }
                                                        }
                                                    }
                                                    if (!bTriggering || (captureFusion && stop)) { break; }
                                                    Thread.Sleep(1);
                                                }

                                                ShowMessage(item.Key + _3DLaserGlueInspection.Resources.LanguageDict.SimulatedImageTraversalCompleted);

                                            });
                                            if (captureFusion) fusionReplayTasks.Add(replayTask);


                                        }
                                    }
                                }
                            }
                        }
                        indexImageCut++;

                        ////输出拍照中信号
                        //if (!Write(DO.Triggering, true)) return;

                        //等触发信号OFF
                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.WaitingForTriggerSignalOff);
                        while (true)
                        {
                            if (stop) return;

                            bool val;

                            if (robot.Read(DI.isPGONEnd, out val))
                            {
                                if (val == true)
                                {
                                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedTriggerSignalOff);
                                    break;
                                }
                            }
                            else
                            {
                                ShowMessage(robot.ErrMsg, LogType.warn);
                                return;
                            }

                            if (robot.Read(DI.END, out val))
                            {
                                if (val == true)
                                {
                                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedEndSignalExitThePhotoLoop, LogType.warn);

                                    break;
                                }
                            }
                            else
                            {
                                ShowMessage(robot.ErrMsg, LogType.warn);
                                return;
                            }

                            if (robot.Read(DI.Abort, out val))
                            {
                                if (val == true)
                                {
                                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedAbortSignalProcessRestarts, LogType.warn);

                                    break;
                                }
                            }
                            else
                            {
                                ShowMessage(robot.ErrMsg, LogType.warn);
                                return;
                            }

                            //if (isPGONEnd == true)
                            //{
                            //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedTriggerSignalOff);
                            //    break;
                            //}

                            //if (isEND == true)
                            //{
                            //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedEndSignalExitThePhotoLoop, LogType.warn);
                            //    bEnd = true;
                            //    break;
                            //}
                            //if (isAbort == true)
                            //{
                            //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceivedAbortSignalProcessRestarts, LogType.warn);
                            //    bAbort = true;
                            //    break;
                            //}
                            Thread.Sleep(1);
                        }
                        // 回复信号
                        if (robotType == RobotType.KukaRobot && robotConnectType == RobotConnectType.TCPIP)
                        {
                            if (!robot.Write(DO.TotalResultOK, true)) return;
                        }
                        //收到信号后，就立刻恢复状态
                        switch (robotType)
                        {
                            case RobotType.KukaRobot:
                                ((KukaRobot)robot).resetSignal();
                                break;
                            case RobotType.KawasakiRobot:

                                ((KawasakiRobot)robot).resetSignal();
                                break;
                        }
                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.WaitingForDataConversionToComplete);

                        if (!simulation)
                        {
                            //停止拍照
                            foreach (var item in camParam)
                            {
                                if (item.Value.Enable)
                                {
                                    if (!cams[item.Value.CamName].IsGrabbing || cams[item.Value.CamName].StopGrabbing())
                                    {
                                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.StopCollectionSuccessfully);
                                    }
                                    else
                                    {
                                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.StopCollectionFailed + cams[item.Value.CamName].ErrMsg, LogType.ng);
                                    }
                                }
                            }

                        }
                        if (captureFusion && simulation && !bAbort)
                        {
                            while (fusionReplayTasks.Any(task => !task.IsCompleted))
                            {
                                if (stop) return;
                                Thread.Sleep(5);
                            }
                        }
                        lock (captureGate)
                        {
                            // 等已进入的回调完成，使检测任务和后续保存看到稳定的分段数据。
                            bTriggering = false;
                        }
                        if (captureFusion)
                        {
                            if (bAbort) bRobotRun = false;
                            closedFusionSegments[captureSegment] = Stopwatch.GetTimestamp();
                            if (!bAbort)
                            {
                                // 位置匹配和末帧宽高完成后才能应答该段，避免先回写 OK 再出现 NG。
                                while (!completedFusionSegments.ContainsKey(captureSegment))
                                {
                                    if (stop) return;
                                    if (tasks["Cam1"].IsCompleted)
                                    {
                                        partResult = totalResult = false;
                                        ShowMessage($"第 {captureSegment + 1} 段融合检测任务提前退出。", LogType.ng);
                                        break;
                                    }
                                    Thread.Sleep(5);
                                }
                            }
                        }

                        ////关闭拍照中信号
                        //if (!Write(DO.Triggering, false)) return;

                        if (stop) return;
                        if (bEnd) break;
                        if (bAbort) break;

                        //回复触发OFF信号

                        if (partResult || isDemoMode)
                        {
                            //SocketSend(0);
                            if (!robot.Write(DO.PartResultOK, true)) return;

                        }
                        else
                        {
                            //SocketSend(-1);
                            if (!robot.Write(DO.PartResultNG, true)) return;

                        }

                        //判断段数是否足够
                        if (indexImageCut + 1 >= set.CutSets.Count)
                        {

                            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.TheNumberOfCameraSegmentsIsSufficient + $"({indexImageCut + 1}/{set.CutSets.Count})，" + _3DLaserGlueInspection.Resources.LanguageDict.ExitThePhotoLoop);

                            break;
                        }
                        else
                        {
                            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.InsufficientNumberOfPhotoSegments + $"({indexImageCut + 1}/{set.CutSets.Count})，" + _3DLaserGlueInspection.Resources.LanguageDict.ContinueThePhotoLoop);
                        }
                    }


                    if (stop) return;
                    if (bAbort)
                    {
                        if (set.CutSets.Any(cut => cut.UseLaserSectionFusion))
                        {
                            bRobotRun = false;
                            while (!taskRobot.IsCompleted || tasks.Values.Any(task => !task.IsCompleted) || !taskShow2D.IsCompleted)
                            {
                                if (stop) return;
                                Thread.Sleep(5);
                            }
                        }
                        continue;
                    }
                    bRobotRun = false;

                    //等待机器人处理完成
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.WaitingForTheRobotToCompleteProcessing);
                    while (!taskRobot.IsCompleted)
                    {
                        Thread.Sleep(10);
                        if (stop) return;
                    }
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.RobotProcessingCompleted);


                    //等待图像处理完成
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.WaitingForImageProcessingToComplete);
                    foreach (var item in tasks.Values)
                    {
                        while (!item.IsCompleted)
                        {
                            Thread.Sleep(10);
                            if (stop) return;
                        }
                    }
                    RefreshOFFEvent();
                    RefreshPointsEvent();

                    ////等待3d显示完毕
                    //while (!taskShow3D.IsCompleted)
                    //{
                    //    Thread.Sleep(10);
                    //    if (stop) return;
                    //}

                    //等待3d处理完成
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.WaitingForTheCompletionOf3DImageProcessing);

                    //while (!taskPoint3D.IsCompleted)
                    //{
                    //    Thread.Sleep(10);
                    //    if (stop) return;
                    //}
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ImageProcessingCompleted);

                    //保存检测结果文件
                    if (true && simulation)
                    {
                        foreach (var camID in glueDataDict.Keys)
                        {
                            var camResultDir = glueDataDict[camID];
                            for (int partID = 0; partID < camResultDir.Count; partID++)
                            {
                                var partResultDict = camResultDir[partID];

                                string path = simulationPath + $"\\{camID}_{partID}_result.csv";
                                if (!File.Exists(path))
                                    File.Create(path).Close();

                                using (StreamWriter sw = new StreamWriter(path, true, Encoding.UTF8))
                                {

                                    foreach (var imageID in partResultDict.Keys)
                                    {
                                        var imageResult = partResultDict[imageID];
                                        sw.Write($"{imageResult.glueWidth},");
                                        sw.Write($"{imageResult.glueHeight},");
                                        sw.Write($"{imageResult.glueArea}\r\n");
                                    }
                                }
                            }
                        }
                    }


                    // 暂时屏蔽
                    if (partResult)
                    {
                        mainModel.OKCountControl++;
                    }
                    else
                    {
                        mainModel.NGCountControl++;
                    }
                    mainModel.totalCountControl = mainModel.OKCountControl + mainModel.NGCountControl;

                    mainModel.passRateControl = ((double)mainModel.OKCountControl * 100 / mainModel.totalCountControl).ToString("0.00") + "%";

                    mainModel.resultControl = partResult ? "OK" : "NG";
                    mainModel.resultColorControl = partResult ? "#FF06BD00" : "Red";

                    //获取胶长结果
                    double glueLenthShow = -1;
                    //目前只支持检测一个胶长，显示也只显示一个
                    for (int i = 0; i < set.CutSets.Count; i++)
                    {
                        if (set.CutSets[i].glueLenthDetEnable)
                        {
                            foreach (var item2 in glueLenthDict)
                            {
                                //只取所有相机的第一个
                                if (item2.Value[i] > 0)
                                {
                                    glueLenthShow = item2.Value[i];
                                    break;
                                }

                            }
                        }
                        //只取所有段的第一个
                        if (glueLenthShow != -1)
                        {
                            break;
                        }
                    }

                    //获取胶体积
                    double glueVShow = -1;
                    foreach (var item in glueVols)
                    {
                        foreach (var item2 in item.Value)
                        {
                            foreach (var item3 in item2)
                            {
                                if (glueVShow == -1)
                                {
                                    glueVShow = item3.Value;
                                }
                                else
                                {
                                    glueVShow += item3.Value;
                                }
                            }
                        }
                    }



                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        CarResultRecord carResultRecord = new CarResultRecord();
                        carResultRecord.CarDetTime = dateTime.ToString("yyyy-MM-dd HH:mm:ss");
                        carResultRecord.CarID = ID.ToString();

                        if (glueLenthShow != -1)
                        {
                            carResultRecord.GlueLenth = glueLenthShow.ToString("f2") + "mm";
                        }
                        else
                        {
                            carResultRecord.GlueLenth = "-";
                        }

                        if (glueVShow != -1)
                        {
                            carResultRecord.GlueV = glueVShow.ToString("f2") + "mm³";
                        }
                        else
                        {
                            carResultRecord.GlueV = "-";
                        }

                        carResultRecord.CarResult = partResult ? "OK" : "NG";

                        mainModel.CarResultRecords.Insert(0, carResultRecord);

                    });

                    //存图
                    if (!simulation)
                    {
                        if ((partResult && set.OtherSet.SaveOKImage) || (!partResult && set.OtherSet.SaveNGImage))
                        {
                            try
                            {
                                string OKNG = partResult ? "OK" : "NG";
                                string basePath = $"{set.OtherSet.SaveImagePath}\\{car.Name}\\{dateTime:yyyy-MM-dd}\\{dateTime:yyyy-MM-dd HH_mm_ss} {inVIN} {OKNG}";
                                EnqueueInspectionImageSave(basePath, inVIN, currentCameraIsSevenAxis);
                            }
                            catch (Exception ex)
                            {
                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ImageStorageException + ex.ToString(), LogType.ng);
                            }
                        }
                    }

                    //保存数据库
                    if (!simulation)
                    {
                        try
                        {
                            if (sqlEnable)
                            {
                                sql?.Open();
                                sql?.BeginTransaction();
                                try
                                {

                                    //车辆信息表
                                    Dictionary<string, string> 车辆信息表 = new Dictionary<string, string>
                                        {
                                            { "时间", dateTime.ToString("yyyy-MM-dd HH:mm:ss") },
                                            { "产品号", ID.ToString() },
                                            { "VIN码", inVIN },
                                            { "检测结果", totalResult?"1":"0"  },
                                        };
                                    int r = sql.InsertRow(sql.Database + ".产品信息表", 车辆信息表);

                                    //测点数据表,遍历所有测点结果
                                    //         public Dictionary<string, SynchronizedList<Dictionary<long, Data>>> glueDataDict = new Dictionary<string, SynchronizedList<Dictionary<long, Data>>>();

                                    foreach (var camKey in glueDataDict.Keys)
                                    {
                                        //sql.InsertRow(sql.Database + ".测点数据表", sqlValuePairs[item]);
                                        for (int segID = 0; segID < glueDataDict[camKey].Count; segID++)
                                        {
                                            foreach (var imgID in glueDataDict[camKey][segID].Keys)
                                            {
                                                Dictionary<string, string> sqlValue = new Dictionary<string, string>
                                               {
                                                    { "时间", dateTime.ToString("yyyy-MM-dd HH:mm:ss") },
                                                    { "产品号", ID.ToString() },
                                                    { "VIN码", inVIN },
                                                     { "相机", camKey },
                                                     { "段位号", segID.ToString() },
                                                     { "点位号", imgID.ToString() },
                                                     { "胶宽", glueDataDict[camKey][segID][imgID].glueWidth.ToString() },
                                                     { "胶高", glueDataDict[camKey][segID][imgID].glueHeight.ToString() },
                                                     { "胶面积", glueDataDict[camKey][segID][imgID].glueArea.ToString() },
                                                     { "检测结果", glueResultDict[camKey][segID][imgID].Result?"1":"0" },
                                               };
                                                sql.InsertRow(sql.Database + ".测点数据表", sqlValue);
                                            }
                                        }

                                    }

                                    sql.Commit();
                                }
                                catch (Exception ex)
                                {
                                    sql.Rollback();
                                    ShowMessage(ex.ToString(), LogType.warn);
                                }
                                sql?.Close();
                            }
                        }
                        catch (Exception ex)
                        {
                            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.DatabaseWriteException + ex, LogType.warn);
                        }

                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.DatabaseWriteCompleted);
                    }


                    ////保存涂胶坐标
                    //{
                    //    using (FileStream stream = new FileStream($"./resultCenterPointValues.xml", FileMode.Create))
                    //    {
                    //        //转化
                    //        List<double[]> pose = new List<double[]>();
                    //        foreach (var poseKey in ResultCenter3DPoint["Cam3"][0])
                    //        {
                    //            pose.Add(new double[] { poseKey.Value.X, poseKey.Value.Y, poseKey.Value.Z, 0,0,0,2 });
                    //        }
                    //        new XmlSerializer(pose.GetType()).Serialize(stream, pose);
                    //    }
                    //}


                    //等待开始信号OFF
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.WaitingForTheStartSignalToTurnOff);
                    while (true)
                    {
                        bool val;

                        if (robot.Read(DI.isStartEnd, out val))
                        {
                            if (val == true)
                            {
                                mainModel.jobSwitchLabelColorControl = labelColorEnum["gray"];
                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceiveTheStartSignalToTurnOff);
                                break;
                            }
                        }
                        else
                        {
                            ShowMessage(robot.ErrMsg, LogType.warn);
                            return;
                        }

                        //if (isStartEnd)
                        //{
                        //    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ReceiveTheStartSignalToTurnOff);
                        //    break;
                        //}

                        Thread.Sleep(60);
                        if (stop) return;
                    }
                    //收到信号后，就立刻恢复状态
                    switch (robotType)
                    {
                        case RobotType.KukaRobot:
                            ((KukaRobot)robot).resetSignal();
                            break;
                        case RobotType.KawasakiRobot:

                            ((KawasakiRobot)robot).resetSignal();
                            break;
                    }
                    if (totalResult || isDemoMode)
                    {
                        //SocketSend(0);
                        if (!robot.Write(DO.TotalResultOK, true)) return;

                    }
                    else
                    {
                        //SocketSend(-1);
                        if (!robot.Write(DO.TotalResultNG, true)) return;

                    }

                    // 发送信号给PLC
                    if (isUsePLC)
                    {
                        if (totalResult || isDemoMode)
                        {
                            //SocketSend(0);
                            if (!plc.Write(DO.Result, 1)) return;

                        }
                        else
                        {
                            //SocketSend(-1);
                            if (!plc.Write(DO.Result, 0)) return;

                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ProcessException + ex.ToString(), LogType.ng);
            }
            finally
            {
                try
                {
                    mainModel.jobSwitchLabelColorControl = labelColorEnum["gray"];
                    robot.Write(DO.Ready, false);

                    robot.Close();
                    plc.Close();
                    //io.Close();
                    //关闭激光和相机
                    foreach (var cam in cams.Values)
                    {
                        if (cam.IsOpen)
                        {
                            if (cam.SetLine1Inverter(false))
                            {
                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + "(" + cam.Name + ")" + _3DLaserGlueInspection.Resources.LanguageDict.LaserSuccessfullyTurnedOff);
                            }
                            else
                            {
                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + "(" + cam.Name + ")" + _3DLaserGlueInspection.Resources.LanguageDict.LaserShutdownFailed + cam.ErrMsg, LogType.ng);
                            }
                            if (cam.Close())
                            {
                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + "(" + cam.Name + ")" + _3DLaserGlueInspection.Resources.LanguageDict.CloseSuccessfully);
                            }
                            else
                            {
                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + "(" + cam.Name + ")" + _3DLaserGlueInspection.Resources.LanguageDict.ClosingFailed + cam.ErrMsg, LogType.ng);
                            }
                        }
                    }
                }
                finally
                {
                    try
                    {
                        // 检测线程退出前已停止提交；设备先关闭，后台只处理已经独立移交的批次。
                        WaitForInspectionImageSavesAsync().GetAwaiter().GetResult();
                    }
                    finally
                    {
                        try
                        {
                            mainModel.buttonRunContentControl = _3DLaserGlueInspection.Resources.LanguageDict.Start;
                            mainModel.buttonRunTagControl = "\uE658";
                            mainModel.softwareRunLabelColorControl = labelColorEnum["red"];
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine("恢复运行显示失败：" + ex);
                        }
                        finally
                        {
                            // 即使清理或显示恢复异常，也必须让窗口收到运行结束通知。
                            RunFinished?.Invoke();
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 初始化本次车型检测、设备参数和结果容器，并启动姿态采集、逐帧处理及结果显示任务。
        /// 各相机、各段自动选择连续轨迹或起点邻域图片，兼容旧 A/B 基准。融合仿真在读完录制文件后直接发布位姿，供各段按图像时间键取样。
        /// </summary>
        /// <param name="ID">输出当前通讯车型编号。</param>
        /// <param name="car">输出读取的车型与相机参数组配置。</param>
        /// <param name="inVIN">输出本次产品标识，未取得时沿用既有空值约定。</param>
        /// <param name="dateTime">输出本次检测的本地记录时间。</param>
        /// <param name="camParam">输出当前参数组的相机配置集合。</param>
        /// <param name="set">输出已加载的车型检测参数；资源由主流程的既有清理逻辑管理。</param>
        /// <returns>初始化并安排任务成功时为 true，设备、参数或停止条件不满足时为 false。</returns>
        /// <remarks>由唯一主流程线程调用；后台任务使用参数快照，临时映射不写入配置文件。二维检测点随显示回调登记到 UI 线程持有的列表。</remarks>
        private bool initRun(out ushort ID, out Car car, out string inVIN, out DateTime dateTime, out Dictionary<string, CamParam> camParam, out Setting set)
        {
            runtimeImageParameterOffsets.Clear();
            fusionParameters.Clear();
            fusionReviewFrames.Clear();
            fusionPlotSettings.Clear();
            closedFusionSegments.Clear();
            completedFusionSegments.Clear();
            set = new Setting("1");
            inVIN = "1";
            camParam = new Dictionary<string, CamParam>();
            dateTime = DateTime.Now;

            //清除数据s
            clearData();

            //获取产品号
            ID = 0;
            car = new Car();

            ushort CarNumber;

            if (!robot.Read(DI.CarNumber, out CarNumber)) return false;
            if (CarNumber == 0)
            {
                ShowMessage($"读取车型为0，重读中");
                while (CarNumber == 0)
                {

                    if (!robot.Read(DI.CarNumber, out CarNumber)) return false;
                    Thread.Sleep(100);

                }
            }
           



            ID = CarNumber;

            if (isHandVIN)
            {
                inVIN = handVIN;
            }
            else
            {
                if (isUsePLC)
                {
                    if (plc.Read(DI.InVIN, out inVIN))
                    {

                        ShowMessage($"VIN 读取成功：{inVIN}");
                    }
                    else
                    {
                        ShowMessage(robot.ErrMsg, LogType.warn);
                        return false;
                    }
                }
            }
            



            SetCurrentRunID(inVIN);
            bool isExist = false;
            foreach (var item in cars.Cars.Values)
            {
                if (item.IDs.Contains(ID))
                {
                    car = item;
                    isExist = true;
                    break;
                }
            }
            if (!isExist)
            {
                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ThereIsNoVehicleModelAvailable + " " + ID, LogType.ng);
                return false; 
            }


            //获取车架号VIN
            dateTime = DateTime.Now;
            mainModel.productIDControl = ID.ToString();
            mainModel.nameControl = car.Name;
            mainModel.VINControl = inVIN;
            mainModel.timeControl = dateTime.ToString("G");
            mainModel.resultControl = "--";
            mainModel.resultColorControl = "White";



            //检测参数是否存在
            string camParamName = car.CamParamName;
            if (!Params.Param.TryGetValue(camParamName, out camParam))
            {
                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.NoCameraParametersExist + camParamName, LogType.ng);
                return false;
            }
            // 通知 UI 相机参数数量（可能在非 UI 线程调用，调用方需在 UI 线程处理）
            try
            {
                CamCountChanged?.Invoke(camParam?.Count ?? 0);
            }
            catch { }
            if (!sets.TryGetValue(car.Name, out set))
            {
                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.NoProductParametersExist + car.Name, LogType.ng);
                return false;
            }
            if (stop) return false;





            Setting set_copy = set;
            bool hasFusionSections = set_copy.CutSets.Any(cut => cut.UseLaserSectionFusion);
            if (hasFusionSections
                && (!camParam.TryGetValue("Cam1", out CamParam fusionReferenceCamera) || !fusionReferenceCamera.Enable))
            {
                ShowMessage("启用涂胶融合的车型需要在相机组中启用 Cam1，以提供采图时间和起点基准。", LogType.ng);
                return false;
            }
            //显示NumericalModelDiagram
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                trajectoryFrames.Clear();
                DispImageHWindowNumericalModelDiagramEvent(GlobalVarAndFunc.ConvertMatToBitmapImage(set_copy.image));
            });



            List<double>[] rowss = new List<double>[set.XLDDatas.Count];
            List<double>[] colss = new List<double>[set.XLDDatas.Count];
            List<double>[] angless = new List<double>[set.XLDDatas.Count];
            for (int i = 0; i < set.XLDDatas.Count; i++)
            {
                if (set.XLDDatas[i].ControlRows.Length < 2)
                {
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.TheDisplayedTrajectoryIsNotSetProperly);
                    return false; 

                }
                if (set.CutSets[i].EndImageIndex > set.CutSets[i].StartImageIndex)
                {

                    if (set.mapper.isCalib())
                    {
                        var pts2D = set.mapper.getMapping2DPoint();

                        for (int j = 0; j < pts2D.Count; j++)
                        {
                            //暂时默认绘制45度角的交叉图标
                            hWindowNumericalModelDiagramDispCross( pts2D[j][1], pts2D[j][0], 45, set.CutSets[i].Size, Colors.Blue);
                        }
                    }
                    else
                    {
                        int setCount = set.CutSets[i].EndImageIndex - set.CutSets[i].StartImageIndex + 1;
                        if (setCount < 1) setCount = 1;
                        Vision.XLDDataDivide(set.XLDDatas[i], setCount, out rowss[i], out colss[i], out angless[i]);

                        for (int j = 0; j < setCount; j++)
                        {
                            hWindowNumericalModelDiagramDispCross(rowss[i][j], colss[i][j], angless[i][j], set.CutSets[i].Size, Colors.Blue);
                        }
                    }

                   
                }
                else
                {
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.TheStartingAndEndingImageNumbersDisplayedAreNotSetProperly);

                    return false;
                }
            }
            if (stop) return false;

            //连相机
            foreach (var item in camParam)
            {
                item.Value.Key = item.Key;
                if (item.Value.Enable)
                {
                    if (!cams.TryGetValue(item.Value.CamName, out Cam cam))
                    {
                        cam = new Cam();

                        cams.Add(item.Value.CamName, cam);
                    }
                    if (!simulation)
                    {
                        if (!cam.IsOpen)
                        {
                            if (cam.OpenBySN(item.Value.CamName))
                            {
                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.OpenSuccessful);
                            }
                            else
                            {
                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.OpenFailed + cam.ErrMsg, LogType.ng);
                                //Invoke(new Action(() =>
                                //{
                                //    e灯颜色 = 灯颜色.红;
                                //    label相机.Refresh();
                                //}));
                                mainModel.camCommunicationLabelColorControl = labelColorEnum["red"];

                                return false;
                            }
                        }
                        if (cam.InitSet(item.Value, false))
                        {
                            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.InitializationSettingsSuccessful);
                        }
                        else
                        {
                            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.InitializationSettingsFailed + cam.ErrMsg, LogType.ng);
                            //return;
                        }
                    }
                }
                else
                {
                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + " " + item.Value.CamName + _3DLaserGlueInspection.Resources.LanguageDict.NotEnabled);
                }
            }
            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.CameraConnectionCompleted);
            mainModel.camCommunicationLabelColorControl = labelColorEnum["green"];


            //初始化数据
            foreach (var item in camParam)
            {
                if (item.Value.Enable)
                {
                    if (Params.CamPar.ContainsKey(camParamName) && Params.CamPar[camParamName].ContainsKey(item.Key))
                    {
                        if (Params.LightInCam.ContainsKey(camParamName) && Params.LightInCam[camParamName].ContainsKey(item.Key))
                        {
                            if (Params.LightToCam.ContainsKey(camParamName) && Params.LightToCam[camParamName].ContainsKey(item.Key))
                            {
                                if (Params.CamToCam1.ContainsKey(camParamName) && Params.CamToCam1[camParamName].ContainsKey(item.Key))
                                {
                                    if (Params.CenterToCam1.ContainsKey(camParamName) && Params.CenterToCam1[camParamName].ContainsKey(item.Key))
                                    {
                                        if (Params.CamHandEyeType.ContainsKey(camParamName) && Params.CamHandEyeType[camParamName] == CameraHandEyeType.EyeInHand)
                                        {
                                            if (Params.Cam1ToTool.ContainsKey(camParamName) && Params.Cam1ToTool[camParamName].ContainsKey(item.Key))
                                            {

                                            }
                                            else
                                            {
                                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.CoordinateConversionCamtotoolDoesNotExist, LogType.ng);
                                                return false;
                                            }
                                        }
                                        else if (Params.CamHandEyeType.ContainsKey(camParamName)
                                            && Params.CamHandEyeType[camParamName] == CameraHandEyeType.SevenAxis)
                                        {
                                            SevenAxisCalibrationData calibration = null;
                                            if (Params.SevenAxisCalibration.ContainsKey(camParamName))
                                            {
                                                Params.SevenAxisCalibration[camParamName].TryGetValue(
                                                    item.Key, out calibration);
                                            }
                                            if (calibration == null || calibration.Tbm == null
                                                || calibration.Tmc == null || calibration.Tbm.Empty()
                                                || calibration.Tmc.Empty())
                                            {
                                                ShowMessage("SevenAxisCalibration", LogType.ng);
                                                return false;
                                            }
                                        }
                                        else
                                        {
                                            if (Params.Cam1ToBase.ContainsKey(camParamName) && Params.Cam1ToBase[camParamName].ContainsKey(item.Key))
                                            {

                                            }
                                            else
                                            {
                                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.CoordinateConversionCamToBaseDoesNotExist, LogType.ng);
                                                return false;
                                            }
                                        }

                                    }
                                    else
                                    {
                                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.CoordinateConversionCenterToCam1DoesNotExist, LogType.ng);
                                        return false;
                                    }

                                }
                                else
                                {
                                    ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.CoordinateConversionCamToCam1DoesNotExist, LogType.ng);
                                    return false;
                                }

                               
                            }
                            else
                            {
                                ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.CoordinateConversionLighttocamDoesNotExist, LogType.ng);
                                return false;
                            }
                        }
                        else
                        {
                            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.ExternalParameterLightincamDatDoesNotExist, LogType.ng);
                            return false;
                        }
                    }
                    else
                    {
                        ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + $" ({item.Key}:{item.Value.CamName})" + _3DLaserGlueInspection.Resources.LanguageDict.TheInternalReferenceCamparamCalDoesNotExist, LogType.ng);
                        return false;
                    }

                    var dictImageKey = new SynchronizedList<SynchronizedList<long>>();
                    ImageKeys.Add(item.Key, dictImageKey);
                    var dictImage = new SynchronizedList<Dictionary<long, Mat>>();
                    Images.Add(item.Key, dictImage);

                    var dictRobotPose = new SynchronizedList<Dictionary<long, PoseParameters>>();
                    Robot3DPose.Add(item.Key, dictRobotPose);

                    var dictCamCenter3DPose = new SynchronizedList<Dictionary<long, PoseParameters>>();
                    CamCenter3DPoseDict.Add(item.Key, dictCamCenter3DPose);
                    

                    var dictResultCenter3DPoint = new SynchronizedList<Dictionary<long, Point3D>>();
                    ResultCenter3DPoint.Add(item.Key, dictResultCenter3DPoint);


                    var dictX = new SynchronizedList<Dictionary<long, List<double>>>();
                    Point3DXs.Add(item.Key, dictX);
                    var dictY = new SynchronizedList<Dictionary<long, List<double>>>();
                    Point3DYs.Add(item.Key, dictY);
                    var dictZ = new SynchronizedList<Dictionary<long, List<double>>>();
                    Point3DZs.Add(item.Key, dictZ);
                    var dictXLD = new SynchronizedList<Dictionary<long, Mat>>();

                    var dictV = new SynchronizedList<Dictionary<long, double>>();
                    glueVols.Add(item.Key, dictV);

                    outLineDict.Add(item.Key, dictXLD);
                    var dictRegion = new SynchronizedList<Dictionary<long, Mat>>();
                    glueRegionDict.Add(item.Key, dictRegion);
                    var dictRegionRectangle2 = new SynchronizedList<Dictionary<long, Mat>>();
                    glueSmallRectRegionDict.Add(item.Key, dictRegionRectangle2);
                    var dictData = new SynchronizedList<Dictionary<long, Data>>();
                    glueDataDict.Add(item.Key, dictData);
                    var dictResult = new SynchronizedList<Dictionary<long, BResult>>();
                    glueResultDict.Add(item.Key, dictResult);

                    var dict2DCheckPoint = new SynchronizedList<Dictionary<long, System.Windows.Point>>();
                    glue2DCheckPoint.Add(item.Key, dict2DCheckPoint);


                    indexImageCutProcessDict.Add(item.Key, 0);

                    indexResultShowDict.Add(item.Key, 0);

                    displaySize.Add(item.Key, new SynchronizedList<System.Windows.Size>());



                    var glueLenth = new SynchronizedList<double>();
                    glueLenthDict.Add(item.Key, glueLenth);
                    var glueLenthResultEndID = new SynchronizedList<int>();
                    glueLenthResultEndIDDict.Add(item.Key, glueLenthResultEndID);
                    var glueLenthResultEnd = new SynchronizedList<PoseParameters>();
                    glueLenthResultEndPoseDict.Add(item.Key, glueLenthResultEnd);

                    var glueLenthResultStartID = new SynchronizedList<int>();
                    glueLenthResultStartIDDict.Add(item.Key, glueLenthResultStartID);
                    var glueLenthResultStart = new SynchronizedList<PoseParameters>();
                    glueLenthResultStartPoseDict.Add(item.Key, glueLenthResultStart);
                }
            }
            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.InitializeDataSuccessfully);

            indexImageCut = -1;//指示正在图像采集段数
            partResult = true;
            if (stop) return false;

            // 3D 每隔100毫秒再刷新一下结果
            RefreshOnEvent(500, true);
            bRobotRun = true;
            // 仿真姿态文件的 7/8 个字段由当前车型的相机类型决定。
            if (!Params.CamHandEyeType.TryGetValue(camParamName, out CameraHandEyeType currentHandEyeType))
            {
                ShowMessage("The hand-eye type of the current camera is missing.", LogType.ng);
                return false;
            }
            bool sevenAxisRobot = currentHandEyeType == CameraHandEyeType.SevenAxis;
            watch.Restart();
            //启动机器人姿态获取(安川20ms)
            taskRobot = Task.Run(() =>
            {
                // 暂时屏蔽
                RefreshOnEvent(500, true);
                //form3DShow.RefreshOn(10, true);
                double colorUpperLimit = -0.5;
                double colorLowerLimit = 0.5;
                double rangeSize = colorLowerLimit - colorUpperLimit;
                if (simulation)
                {
                    SynchronizedList<long> robotPoseKeysSimulation = new SynchronizedList<long>();
                    SynchronizedList<Wpf_Replace_halcon.PoseParameters> robotPoseValuesSimulation = new SynchronizedList<Wpf_Replace_halcon.PoseParameters>();
                    string basePath = simulationPath;
                    try
                    {
                        string robotPoseKeysPath = $"{basePath}\\robotPoseKeys.xml";
                        if (File.Exists(robotPoseKeysPath))
                        {
                            XmlSerializer xml = new XmlSerializer(typeof(SynchronizedList<long>));
                            using (FileStream stream = new FileStream(robotPoseKeysPath, FileMode.OpenOrCreate))
                            {
                                var paramList = (SynchronizedList<long>)xml.Deserialize(stream);
                                if (paramList != null)
                                {
                                    robotPoseKeysSimulation = paramList;
                                }
                                else
                                {
                                    ShowMessage(robotPoseKeysPath + _3DLaserGlueInspection.Resources.LanguageDict.FileFormatException);
                                    return;
                                }
                            }
                        }
                        else
                        {
                            ShowMessage(robotPoseKeysPath + _3DLaserGlueInspection.Resources.LanguageDict.FileDoesNotExist);
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        ShowMessage(ex.ToString());
                        return;
                    }
                    try
                    {
                        string robotPoseValuesPath = $"{basePath}\\robotPoseValues.xml";
                        if (File.Exists(robotPoseValuesPath))
                        {
                            XmlSerializer xml = new XmlSerializer(typeof(SynchronizedList<double[]>));
                            using (FileStream stream = new FileStream(robotPoseValuesPath, FileMode.OpenOrCreate))
                            {
                                var paramList = (SynchronizedList<double[]>)xml.Deserialize(stream);
                                if (paramList != null)
                                {
                                    robotPoseValuesSimulation.Clear();
                                    //robotPoseValues = paramList;
                                    foreach (var pose in paramList)
                                    {
                                        if (!SevenAxisRobotSupport.TryReadRecordedPose(
                                            pose, sevenAxisRobot, out PoseParameters posePara,
                                            out string poseError))
                                        {
                                            ShowMessage(robotPoseValuesPath + ": " + poseError, LogType.ng);
                                            return;
                                        }
                                        robotPoseValuesSimulation.Add(posePara);
                                    }
                                }
                                else
                                {
                                    System.Windows.Forms.MessageBox.Show(robotPoseValuesPath + _3DLaserGlueInspection.Resources.LanguageDict.FileFormatException);
                                    return;
                                }
                            }
                        }
                        else
                        {
                            ShowMessage(robotPoseValuesPath + _3DLaserGlueInspection.Resources.LanguageDict.FileDoesNotExist);
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        ShowMessage(ex.ToString());
                        return;
                    }

                    if (robotPoseKeysSimulation.Count != robotPoseValuesSimulation.Count)
                    {
                        ShowMessage("Robot pose keys and values have different lengths.", LogType.ng);
                        return;
                    }
                    PublishRecordedRobotPoses(robotPoseKeysSimulation, robotPoseValuesSimulation, hasFusionSections);
                }
                else
                {
                    while (bRobotRun)
                    {
                        Wpf_Replace_halcon.PoseParameters hPose;
                        double r7 = 0;
                        bool readOk = sevenAxisRobot ? robot.ReadPose(out hPose, out r7) : robot.ReadPose(out hPose);
                        if (readOk)
                        {
                            if (!SevenAxisRobotSupport.IsFinitePose(hPose, sevenAxisRobot)) return;
                            hPose.R7 = sevenAxisRobot ? r7 : 0;
                            var key = watch.ElapsedTicks;
                            {
                                robotPoseValues.Add(hPose);
                                robotPoseKeys.Add(key);
                            }
                            //form3DShow.InsertNextPoint(hPose.RawData[0], hPose.RawData[1], hPose.RawData[2], (hPose.RawData[2].D - 颜色下限值) / 范围);
                        }
                        ////暂时定间隔20ms
                        //Thread.Sleep(20);

                        //加快到5ms,机器人设置太快不行
                        //Thread.Sleep(5);

                        //暂时先30，后面在测试一下加快
                        Thread.Sleep(30);

                        if (stop) break;
                    }
                }
            });
            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.RobotAttitudeAcquisitionTaskHasBeenInitiatedAndCompleted);

            bool bTaskRun = true;
            var runNgImages = currentNgImages;
            //启动图像处理任务
            foreach (var item in camParam)
            {
                if (item.Value.Enable)
                {
                    /// 相机内参，用于将像素坐标转为图像坐标
                    var hCamPar = Params.CamPar[camParamName][item.Key];
                    /// 用于将图像坐标转为激光坐标，应该是ImageToLight才对。
                    var LightInCam = Params.LightInCam[camParamName][item.Key];
                    /// 用于将激光坐标转为相机坐标
                    var LightToCam = Params.LightToCam[camParamName][item.Key];
                    /// 相机转相机1坐标
                    var CamToCam1 = Params.CamToCam1[camParamName][item.Key];
                    /// 中心坐标转相机1
                    var CenterToCam1 = Params.CenterToCam1[camParamName][item.Key];

                    /// 相机1坐标转为法兰盘坐标
                    Mat Cam1ToTool = null;
                    Mat Cam1ToBase = null;
                    Mat CamToTool = null;
                    Mat CamToBase = null;
                    SevenAxisCalibrationData sevenAxisCalibration = null;
                    // Keep the selected mode strongly typed throughout this frame.
                    // Seven-axis is converted to the legacy eye-to-hand mode only for angle calculation.
                    CameraHandEyeType handEyeType = Params.CamHandEyeType[camParamName];

                    if (Params.CamHandEyeType[camParamName] == CameraHandEyeType.EyeInHand)
                    {
                        Cam1ToTool = Params.Cam1ToTool[camParamName][item.Key];
                        CamToTool = Cam1ToTool * CamToCam1;
                    }
                    else if (handEyeType == CameraHandEyeType.EyeToHand)
                    {
                        //眼在手外，求Cam1ToTool,需要机器人pose才可以完成转换
                        Cam1ToBase = Params.Cam1ToBase[camParamName][item.Key];
                        CamToBase = Cam1ToBase * CamToCam1;
                    }
                    else if (handEyeType == CameraHandEyeType.SevenAxis)
                    {
                        if (!Params.SevenAxisCalibration.ContainsKey(camParamName)
                            || !Params.SevenAxisCalibration[camParamName].TryGetValue(item.Key, out sevenAxisCalibration)
                            || sevenAxisCalibration == null)
                        {
                            ShowMessage("SevenAxisCalibration", LogType.ng);
                            return false;
                        }
                    }

                    tasks.Add(item.Key, Task.Run((Action)(() =>
                    {
                        while (indexImageCut < 0)//等待采集开始，数据集合完成添加
                        {
                            Thread.Sleep(10);
                            if (!bRobotRun) return;
                            if (stop) return;
                        }
                        int indexRobotPose = 1;
                        //int indexImageCutProcessDict[item.Key] = 0;//指示正在图像处理段数

                        indexImageCutProcessDict[item.Key] = 0;
                        while (true)//分段循环
                        {
                            int currentSegment = indexImageCutProcessDict[item.Key];
                            if (currentSegment >= set_copy.CutSets.Count) return;
                            while (currentSegment > indexImageCut)
                            {
                                if (!bRobotRun || !bTaskRun || stop) return;
                                Thread.Sleep(10);
                            }
                            CutSet currentCut = set_copy.CutSets[currentSegment];
                            if (currentCut.UseLaserSectionFusion)
                            {
                                if (item.Key == "Cam1")
                                    ProcessFusionSegment(currentCut, currentSegment, camParamName, set_copy.mapper,
                                        rowss, colss, angless, runNgImages);
                                indexImageCutProcessDict[item.Key]++;
                                continue;
                            }

                            var dictImageKey = ImageKeys[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictImage = Images[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictRobotPose = Robot3DPose[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictResultCenter3DPoint = ResultCenter3DPoint[item.Key][indexImageCutProcessDict[item.Key]];

                            var dictCamCenter3DPose = CamCenter3DPoseDict[item.Key][indexImageCutProcessDict[item.Key]];


                            var dictX = Point3DXs[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictY = Point3DYs[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictZ = Point3DZs[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictV = glueVols[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictXLD = outLineDict[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictRegion = glueRegionDict[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictRegionRectangle2 = glueSmallRectRegionDict[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictData = glueDataDict[item.Key][indexImageCutProcessDict[item.Key]];
                            var dictResult = glueResultDict[item.Key][indexImageCutProcessDict[item.Key]];

                            var dict2DCheckPoint = glue2DCheckPoint[item.Key][indexImageCutProcessDict[item.Key]];

                            var glueLenth = glueLenthDict[item.Key][indexImageCutProcessDict[item.Key]];
                            var glueLenthResultEndID =  glueLenthResultEndIDDict[item.Key][indexImageCutProcessDict[item.Key]];
                            var glueLenthResultEndPose =  glueLenthResultEndPoseDict[item.Key][indexImageCutProcessDict[item.Key]];
                            var glueLenthResultStartID = glueLenthResultStartIDDict[item.Key][indexImageCutProcessDict[item.Key]];
                            var glueLenthResultStartPose =  glueLenthResultStartPoseDict[item.Key][indexImageCutProcessDict[item.Key]];

                            int indexImage = 0;
                            int segmentIndex = indexImageCutProcessDict[item.Key];
                            int cameraIndex = int.Parse(item.Key.Substring(3)) - 1;
                            var segmentSettings = set_copy.CutSets[segmentIndex];
                            var startReference = segmentSettings.ImageStartReferences != null && cameraIndex < segmentSettings.ImageStartReferences.Length
                                ? segmentSettings.ImageStartReferences[cameraIndex] : null;
                            var startMatcher = startReference != null && startReference.UsesSequenceMatching && startReference.IsValid
                                ? new ImageStartSequenceMatcher(startReference) : null;
                            long alignmentKey = GetRuntimeAlignmentKey(item.Key, segmentIndex);
                            if (startReference == null) runtimeImageParameterOffsets[alignmentKey] = 0;
                            // 计数仅属于当前相机、当前检测段，每次采集重新开始。
                            int consecutiveNGCount = 0;
                            bool bRun = true;
                            while (bRun)//段内循环
                            {
                                bool bAdd = false;
                                long imageKey = 0;
                                if (dictImageKey.Count > indexImage)//有新增图片
                                {
                                    if (robotPoseKeys.Count > indexRobotPose)//有新增姿态
                                    {
                                        if (robotPoseKeys[indexRobotPose] >= dictImageKey[indexImage])//循环到的姿态晚于等于图片，处理
                                        {
                                            imageKey = dictImageKey[indexImage];
                                            bAdd = true;
                                        }
                                        else//循环到的姿态早于图片，忽略
                                        {
                                            indexRobotPose++;
                                        }
                                    }
                                    else
                                    {
                                        if (!bRobotRun)//退出条件
                                        {
                                            return;
                                        }
                                        Thread.Sleep(10);
                                    }
                                }
                                else//没有新增图片
                                {
                                    if (indexImageCut > indexImageCutProcessDict[item.Key])//进入下一段条件
                                    {
                                        // 段末完成轨迹或有效起点区间的自动选择；成功后先重放本段，再推进段索引。
                                        if (startMatcher != null && !runtimeImageParameterOffsets.ContainsKey(alignmentKey) && startMatcher.Complete())
                                        {
                                            runtimeImageParameterOffsets[alignmentKey] = startMatcher.MatchedImageId.Value - startReference.ParameterId;
                                            if (startMatcher.UsedAutomaticSelection)
                                                ShowMessage($"{item.Key} 第 {segmentIndex + 1} 段起点参数 {startReference.ParameterId} ↔ 图片 {startMatcher.MatchedImageId.Value}，{startMatcher.ConfirmationMethod}，距离 {startMatcher.BestError * 1000:F3} mm。");
                                            indexImage = 0;
                                            indexRobotPose = 1;
                                            continue;
                                        }
                                        indexImageCutProcessDict[item.Key]++;
                                        bRun = false;
                                    }
                                    else
                                    {
                                        if (!bRobotRun)//退出条件
                                        {
                                            return;
                                        }
                                    }
                                    Thread.Sleep(10);
                                }

                                    if (bAdd)
                                    {
                                        bool replayAlignedFrames = false;
                                        Mat outMaxRegion = null;
                                        Mat outRegionRectangle2 = null;
                                        Mat hXLDCont10mm = null;
                                        Mat lightXY = null;
                                        Mat xy = null;
                                        Mat expandedPixels = null;
                                        bool hXLDCont10mmStored = false;
                                        bool outMaxRegionStored = false;
                                        bool outRegionRectangle2Stored = false;

                                        try
                                    {
                                        int camIndex = item.Key == "Cam1" ? 0 : item.Key == "Cam2" ? 1 : item.Key == "Cam3" ? 2 : 3;
                                        if (set_copy.CutSets.Count > indexImageCutProcessDict[item.Key] && set_copy.CutSets[indexImageCutProcessDict[item.Key]].imageSet.Count > camIndex)
                                        {
                                            var cutSet = set_copy.CutSets[indexImageCutProcessDict[item.Key]];
                                            // 结果保存变量
                                            bool getOutlineResult = false;
                                            bool singleFrameExistOutline = false;
                                            bool singleFrameExistGlue = false;
                                            Data resultData = new Data();
                                            BResult bResult = new BResult();
                                             outMaxRegion = new Mat();
                                             outRegionRectangle2 = new Mat();
                                            List<double> robotX, robotY, robotZ, colorScale;
                                            robotX = new List<double>();
                                            robotY = new List<double>();
                                            robotZ = new List<double>();
                                             double PoseD = 0;
                                             double V = 0;

                                            Point3D resultCenterPoint = new Point3D();

                                            double robotAndCamAngle = double.NaN;

                                            //坐标转换
                                            Wpf_Replace_halcon.PoseParameters robotPose = new PoseParameters();
                                            HMatrixTransform.mathHPose(robotPoseValues[indexRobotPose - 1],
                                                robotPoseValues[indexRobotPose], out robotPose,
                                                (imageKey - robotPoseKeys[indexRobotPose - 1]) /
                                                (double)(robotPoseKeys[indexRobotPose] - robotPoseKeys[indexRobotPose - 1])
                                                );
                                            // 计算机器人移动距离
                                            // 七轴预测结果会随当前帧的 R7 更新 Cam1ToBase 和 CamToBase。
                                            if (handEyeType == CameraHandEyeType.SevenAxis)
                                            {
                                                Mat nextCam1ToBase = null;
                                                Mat nextCamToBase = null;

                                                try
                                                {
                                                    // 七轴预测结果就是当前 R7 对应的 Cam1ToBase。
                                                    // 写回 Cam1ToBase/CamToBase 后，后续直接复用眼在手外的流程。
                                                    if (!SevenAxisRobotSupport.TryPredictCam1ToBase(
                                                        sevenAxisCalibration, robotPose.R7,
                                                        out nextCam1ToBase, out string predictionError))
                                                    {
                                                        ShowMessage("Seven-axis Cam1ToBase prediction failed: "
                                                            + predictionError, LogType.ng);
                                                        return;
                                                    }
                                                    // 先计算新矩阵，成功后再替换旧矩阵，避免留下半更新状态。
                                                    nextCamToBase = nextCam1ToBase * CamToCam1;

                                                    // 七轴矩阵由当前任务创建，下一帧替换前释放旧矩阵。
                                                    // 眼在手外模式引用 Params 中的共享矩阵，不会进入此分支。
                                                    Cam1ToBase?.Dispose();
                                                    Cam1ToBase = nextCam1ToBase;
                                                    nextCam1ToBase = null;

                                                    CamToBase?.Dispose();
                                                    CamToBase = nextCamToBase;
                                                    nextCamToBase = null;
                                                }
                                                finally
                                                {
                                                    // 异常或预测失败时，释放尚未转移所有权的临时矩阵。
                                                    nextCamToBase?.Dispose();
                                                    nextCam1ToBase?.Dispose();
                                                }
                                            }
                                            if (indexImage > 0 && dictRobotPose.TryGetValue(dictImageKey[indexImage - 1], out var previousFramePose))
                                            {
                                                var lastRobotPose = previousFramePose;

                                                PoseD = Math.Sqrt(Math.Pow((robotPose.x - lastRobotPose.x), 2) +
                                                    Math.Pow((robotPose.y - lastRobotPose.y), 2) +
                                                    Math.Pow((robotPose.z - lastRobotPose.z), 2)) * 1000; //单位mm
                                            }

                                            // 三维数据添加机器人坐标
                                            if (Params.CamHandEyeType[camParamName] == CameraHandEyeType.EyeInHand)
                                            {
                                                PoseParameters centerInBase = new PoseParameters();
                                                using (Mat toolToBase = new Mat())
                                                {
                                                    Vision.poseToHomMat3d(robotPose.PoseType, robotPose.x, robotPose.y, robotPose.z,
                                                        robotPose.rx, robotPose.ry, robotPose.rz, toolToBase.CvPtr);
                                                    using (Mat centerToBase = toolToBase * Cam1ToTool * CenterToCam1)
                                                    {
                                                        centerInBase.PoseType = 2;
                                                        Vision.HomMat3dToPose(centerInBase.PoseType, out double centerX, out double centerY,
                                                            out double centerZ, out double centerRX, out double centerRY, out double centerRZ,
                                                            centerToBase.CvPtr);
                                                        centerInBase.x = centerX;
                                                        centerInBase.y = centerY;
                                                        centerInBase.z = centerZ;
                                                        centerInBase.rx = centerRX;
                                                        centerInBase.ry = centerRY;
                                                        centerInBase.rz = centerRZ;
                                                    }
                                                }
                                                dictCamCenter3DPose[imageKey] = centerInBase;
                                            }
                                            else
                                            {
                                                PoseParameters BaseInTool = Vision.PoseInv(robotPose);
                                                PoseParameters centerInTool = new PoseParameters();
                                                using (Mat baseToTool = new Mat())
                                                {
                                                    Vision.poseToHomMat3d(BaseInTool.PoseType, BaseInTool.x, BaseInTool.y, BaseInTool.z,
                                                        BaseInTool.rx, BaseInTool.ry, BaseInTool.rz, baseToTool.CvPtr);
                                                    using (Mat centerToTool = baseToTool * Cam1ToBase * CenterToCam1)
                                                    {
                                                        centerInTool.PoseType = 2;
                                                        Vision.HomMat3dToPose(centerInTool.PoseType, out double centerX, out double centerY,
                                                            out double centerZ, out double centerRX, out double centerRY, out double centerRZ,
                                                            centerToTool.CvPtr);
                                                        centerInTool.x = centerX;
                                                        centerInTool.y = centerY;
                                                        centerInTool.z = centerZ;
                                                        centerInTool.rx = centerRX;
                                                        centerInTool.ry = centerRY;
                                                        centerInTool.rz = centerRZ;
                                                    }
                                                }
                                                dictCamCenter3DPose[imageKey] = centerInTool;
                                            }
                                            dictRobotPose[imageKey] = robotPose;

                                            if (startReference != null && !runtimeImageParameterOffsets.ContainsKey(alignmentKey)
                                                && startReference.ParameterId < cutSet.ImageNum
                                                && startReference.HandEyeType == (int)handEyeType)
                                            {
                                                var center = dictCamCenter3DPose[imageKey];
                                                int? matchedStartId = null;
                                                if (startMatcher != null)
                                                {
                                                    if (startMatcher.AddPoint(indexImage, new ImageStartPoint(center.x, center.y, center.z)))
                                                        matchedStartId = startMatcher.MatchedImageId;
                                                }
                                                else if (!startReference.UsesSequenceMatching && startReference.IsStartCandidate(center.x, center.y, center.z))
                                                {
                                                    matchedStartId = indexImage;
                                                }
                                                if (matchedStartId.HasValue)
                                                {
                                                    // 轨迹或邻域自动选定的图片可能早于当前帧，偏移必须使用选定 ID，不能用完成确认的最新 ID。
                                                    runtimeImageParameterOffsets[alignmentKey] = matchedStartId.Value - startReference.ParameterId;
                                                    if (startMatcher != null && startMatcher.UsedAutomaticSelection)
                                                        ShowMessage($"{item.Key} 第 {segmentIndex + 1} 段起点参数 {startReference.ParameterId} ↔ 图片 {matchedStartId.Value}，{startMatcher.ConfirmationMethod}，距离 {startMatcher.BestError * 1000:F3} mm。");
                                                    // 起点前收到的原图仍在采集集合内；锁定偏移后从本段首帧重放，
                                                    // 保证起点参数 ID 大于零时，其前面的有效参数也能正常检测。
                                                    replayAlignedFrames = true;
                                                }
                                            }
                                            if (replayAlignedFrames) goto FrameProcessingComplete;
                                            if (!runtimeImageParameterOffsets.ContainsKey(alignmentKey))
                                                goto FrameProcessingComplete;
                                            int parameterId = GetRuntimeParameterId(item.Key, segmentIndex, indexImage,
                                                Math.Min(cutSet.ImageNum, cutSet.imageSet[camIndex].Count));
                                            if (parameterId < 0)
                                            {
                                                // 不属于参数范围的前后缀仅保留原图和位姿，结果列表显示为未检测。
                                                dictResult[imageKey] = new BResult { Result = true };
                                                dictData[imageKey] = resultData;
                                                consecutiveNGCount = 0;
                                                goto FrameProcessingComplete;
                                            }
                                            var imageSet = cutSet.imageSet[camIndex][parameterId];

                                            if (imageSet.轮廓检测)
                                            {
                                                xy = Vision.ExtractDetectionPixels(dictImage[imageKey], item.Value, imageSet,
                                                    imageSet.isUseBaseLine, out expandedPixels);

                                                #region 使用传感器中心移动轨迹计算夹角
                                                int intervalCount = 1;
                                                // 即使法兰只转动，存在安装偏移的传感器中心也可能移动。
                                                if (imageSet.isUseAngleOpt && indexImage >= intervalCount
                                                    && dictRobotPose.TryGetValue(dictImageKey[indexImage - intervalCount], out var anglePreviousPose))
                                                {
                                                    // 按真实图片序列取历史位姿，避免重放时误用已预读的后续姿态。
                                                    var lastRobotPose = anglePreviousPose;

                                                    robotAndCamAngle = Vision.GetRobotAndCamAngle(
                                                        SevenAxisRobotSupport.GetLegacyAngleType(handEyeType),
                                                        CamToCam1, CenterToCam1, Cam1ToBase, CamToTool,
                                                        robotPose, lastRobotPose);

                                                    //Console.WriteLine($"imageKey:{imageKey}");
                                                    //Console.WriteLine($"robotAndCamAngle:{robotAndCamAngle}");

                                                }
                                                #endregion

                                                //需要保证检测到有点，并且机器人已经处于移动状态
                                                if (xy != null && xy.Rows > 0 && dictRobotPose.Count > 0)
                                                {
                                                    getOutlineResult = true;

                                                    if (Params.CamHandEyeType[camParamName] == CameraHandEyeType.EyeInHand)
                                                    {
                                                        Vision.pointTransform2CamAndRobot(xy, hCamPar, LightInCam, LightToCam, CamToTool,
                                                    robotPose, out lightXY, out robotX, out robotY, out robotZ);
                                                    }
                                                    else
                                                    {
                                                        //搞个robot的逆pose，后面再专门打包个算法搞逆pose
                                                        PoseParameters BaseInTool = Vision.PoseInv(robotPose);
                                                        Vision.pointTransform2CamAndRobot(xy, hCamPar, LightInCam, LightToCam, CamToBase,
                                                            BaseInTool, out lightXY, out robotX, out robotY, out robotZ);
                                                    }
                                                }


                                            }

                                            // 单帧检测
                                            if (imageSet.轮廓检测)
                                            {
                                                if (imageSet._3DGlueDet)
                                                {

                                                    if (lightXY != null && lightXY.Rows > 0)
                                                    {

                                                        singleFrameExistOutline = true;
                                                        Vision.scalePoint(lightXY, cutSet, 90 - LightInCam.rx, out hXLDCont10mm);
                                                        if (imageSet.isUseAngleOpt)
                                                        {
                                                            double scaleX = Vision.GetRobotAndCamAngleScale(robotAndCamAngle);
                                                            for (int id = 0; id < hXLDCont10mm.Rows; id++)
                                                            {
                                                                hXLDCont10mm.At<double>(id, 0) = hXLDCont10mm.At<double>(id, 0) * scaleX;
                                                            }
                                                        }
                                                        Vision.ApplySizeCorrection(hXLDCont10mm, imageSet);
                                                        //如果存在
                                                        if (!hXLDCont10mm.Empty())
                                                        {

                                                            Mat hXLDContPorcess = null;
                                                            try
                                                            {
                                                                if (imageSet.离散去噪)
                                                                {
                                                                    Vision.TrajectoryDiscreteFilter(hXLDCont10mm, out hXLDContPorcess,
                                                                        imageSet.分段距离 * cutSet.scaleSize, imageSet.成段点数);
                                                                }
                                                                else
                                                                {
                                                                    hXLDContPorcess = hXLDCont10mm.Clone();
                                                                }
                                                                // 气泡检测使用修正后的 hXLDCont10mm 原始点，胶水检测仍使用离散滤波后的点。
                                                                Vision.singleFrameDetAndResult(hXLDContPorcess, imageSet, cutSet,
                                                                    ref singleFrameExistGlue, ref resultData, ref bResult,
                                                                    ref outMaxRegion, ref outRegionRectangle2, hXLDCont10mm,
                                                                    baseLine: Vision.PrepareDetectionBaseLine(dictImage[imageKey], item.Value, hCamPar, LightInCam, imageSet, cutSet,
                                                                        xy, expandedPixels, imageSet.isUseAngleOpt ? Vision.GetRobotAndCamAngleScale(robotAndCamAngle) : 1),
                                                                    glueRoi: ImageGlueRoiSelection.Create(xy, item.Value, imageSet, dictImage[imageKey].Cols, dictImage[imageKey].Rows));
                                                                if (!string.IsNullOrEmpty(resultData.glueRoiError))
                                                                    ShowMessage($"{item.Key} 参数 {parameterId}：{resultData.glueRoiError}", LogType.ng);
                                                            }
                                                            finally
                                                            {
                                                                hXLDContPorcess?.Dispose();
                                                            }

                                                            //计算涂胶体积
                                                            V = resultData.glueArea * PoseD;
                                                        }
                                                        else
                                                        {
                                                            bResult.Result = false;
                                                        }
                                                    }
                                                    else
                                                    {
                                                        bResult.Result = false;
                                                    }
                                                }

                                            }


                                            //胶长检测
                                            if (cutSet.glueLenthDetEnable && getOutlineResult)
                                            {

                                                if (resultData.glueWidth > cutSet.glueWidthThre && parameterId > cutSet.glueStartID && parameterId < cutSet.glueEndID)
                                                {
                                                    if (glueLenthResultStartID == -1)
                                                    {
                                                        glueLenthResultStartID = parameterId;
                                                        glueLenthResultStartPose = robotPose;

                                                    }
                                                    glueLenthResultEndID = parameterId;
                                                    glueLenthResultEndPose = robotPose;


                                                    //胶长结果逻辑处理
                                                    if (glueLenthResultStartID >= 0 && glueLenthResultEndID > glueLenthResultStartID)
                                                    {
                                                        double dx = glueLenthResultEndPose.x - glueLenthResultStartPose.x;
                                                        double dy = glueLenthResultEndPose.y - glueLenthResultStartPose.y;
                                                        double dz = glueLenthResultEndPose.z - glueLenthResultStartPose.z;

                                                        glueLenth = Math.Sqrt(Math.Pow(dx * 1000, 2) + Math.Pow(dy * 1000, 2) + Math.Pow(dz * 1000, 2));

                                                        //结果不是字典，要专门保存一下
                                                        glueLenthDict[item.Key][indexImageCutProcessDict[item.Key]] = glueLenth;
                                                        glueLenthResultEndIDDict[item.Key][indexImageCutProcessDict[item.Key]] = glueLenthResultEndID;
                                                        glueLenthResultEndPoseDict[item.Key][indexImageCutProcessDict[item.Key]] = glueLenthResultEndPose;
                                                        glueLenthResultStartIDDict[item.Key][indexImageCutProcessDict[item.Key]] = glueLenthResultStartID;
                                                        glueLenthResultStartPoseDict[item.Key][indexImageCutProcessDict[item.Key]] = glueLenthResultStartPose;
                                                    }

                                                   
                                                }
                                            }


                                            //点云显示
                                            if (imageSet.轮廓检测)
                                            {
                                                if (xy != null && xy.Rows > 0 && dictRobotPose.Count > 0 && PoseD > 0)
                                                {
                                                    //如果还没到开始id，则跳过显示
                                                    int indexCross = parameterId - cutSet.StartImageIndex;
                                                    int setCount = cutSet.EndImageIndex - cutSet.StartImageIndex + 1;
                                                    if (indexCross >= 0 && indexCross < setCount)
                                                    {
                                                        //间隔显示，减少显示时间
                                                        if (indexCross % displayIntervalID == 0)
                                                        {
                                                            colorScale = new List<double>();
                                                            //计算显示颜色
                                                            for (int i = 0; i < robotZ.Count; i++)
                                                            {
                                                                double color = ((robotZ[i] - cutSet.ShowColorMin / 1000) / ((cutSet.ShowColorMax - cutSet.ShowColorMin) / 1000));

                                                                colorScale.Add(color);
                                                            }
                                                            //显示点云
                                                            Disp3DPointControlEvent(robotX, robotY, robotZ, colorScale);
                                                        }

                                                    }
                                                    //三维数据添加
                                                    dictX.Add(imageKey, robotX);
                                                    dictY.Add(imageKey, robotY);
                                                    dictZ.Add(imageKey, robotZ);
                                                }
                                            }


                                            //胶检测结果整理
                                            if (imageSet.轮廓检测&&imageSet._3DGlueDet)
                                            {
                                                int requiredNGCount = cutSet.consecutiveNGCount > 0 ? cutSet.consecutiveNGCount : 5;
                                                if (bResult.Result)
                                                {
                                                    consecutiveNGCount = 0;
                                                }
                                                else if (consecutiveNGCount < requiredNGCount)
                                                {
                                                    consecutiveNGCount++;
                                                }
                                                if (consecutiveNGCount >= requiredNGCount)
                                                {
                                                    partResult = false;
                                                    totalResult = false;
                                                }
                                                //结果统计
                                                 if (hXLDCont10mm != null && hXLDCont10mm.Rows > 0)
                                                {
                                                    if (dictXLD.ContainsKey(imageKey))
                                                    {
                                                        Mat oldXld = dictXLD[imageKey];
                                                        if (!object.ReferenceEquals(oldXld, hXLDCont10mm))
                                                        {
                                                            oldXld?.Dispose();
                                                        }
                                                        dictXLD[imageKey] = hXLDCont10mm;
                                                    }
                                                    else
                                                    {
                                                        dictXLD.Add(imageKey, hXLDCont10mm);
                                                    }
                                                    hXLDCont10mmStored = true;
                                                }
                                                if (resultData.glueArea > 0)
                                                {
                                                    //体积结果
                                                    if (dictV.ContainsKey(imageKey))
                                                    {
                                                        dictV[imageKey] = V;
                                                    }
                                                    else
                                                    {
                                                        dictV.Add(imageKey, V);
                                                    }
                                                    //胶区域结果
                                                    if (dictRegion.ContainsKey(imageKey))
                                                    {
                                                        Mat oldRegion = dictRegion[imageKey];
                                                        if (!object.ReferenceEquals(oldRegion, outMaxRegion))
                                                        {
                                                            oldRegion?.Dispose();
                                                        }
                                                        dictRegion[imageKey] = outMaxRegion;
                                                    }
                                                    else
                                                    {
                                                        dictRegion.Add(imageKey, outMaxRegion);
                                                    }
                                                    outMaxRegionStored = true;

                                                    // 胶最小外接矩形结果
                                                    if (dictRegionRectangle2.ContainsKey(imageKey))
                                                    {
                                                        Mat oldRectangle = dictRegionRectangle2[imageKey];
                                                        if (!object.ReferenceEquals(oldRectangle, outRegionRectangle2))
                                                        {
                                                            oldRectangle?.Dispose();
                                                        }
                                                        dictRegionRectangle2[imageKey] = outRegionRectangle2;
                                                    }
                                                    else
                                                    {
                                                        dictRegionRectangle2.Add(imageKey, outRegionRectangle2);
                                                    }
                                                    outRegionRectangle2Stored = true;
                                                    // 胶3d坐标中心记录
                                                    if (dictResultCenter3DPoint.ContainsKey(imageKey))
                                                    {
                                                        dictResultCenter3DPoint[imageKey] = resultCenterPoint;
                                                    }
                                                    else
                                                    {
                                                        dictResultCenter3DPoint.Add(imageKey, resultCenterPoint);
                                                    }
                                                }
                                            }
                                            else
                                            {
                                                consecutiveNGCount = 0;
                                            }
                                            if (dictResult.ContainsKey(imageKey))
                                            {
                                                dictResult[imageKey] = bResult;
                                            }
                                            else
                                            {
                                                dictResult.Add(imageKey, bResult);
                                            }
                                            if (dictData.ContainsKey(imageKey))
                                            {
                                                dictData[imageKey] = resultData;
                                            }
                                            else
                                            {
                                                dictData.Add(imageKey, resultData);
                                            }

                                            if (imageSet.轮廓检测 && imageSet._3DGlueDet && !bResult.Result)
                                            {
                                                RegisterNgImage(runNgImages,
                                                    new NgImageResultRecord(item.Key, segmentIndex, indexImage, imageKey));
                                            }


                                        }
                                        else
                                        {
                                            //无检测参数
                                            consecutiveNGCount = 0;
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        consecutiveNGCount = 0;
                                        Console.WriteLine($"ex:{ex.Message}");
                                    }
                                    finally
                                    {
                                        if (!hXLDCont10mmStored)
                                        {
                                            hXLDCont10mm?.Dispose();
                                        }
                                        if (!outMaxRegionStored)
                                        {
                                            outMaxRegion?.Dispose();
                                        }
                                        if (!outRegionRectangle2Stored)
                                        {
                                            outRegionRectangle2?.Dispose();
                                        }
                                        lightXY?.Dispose();
                                        xy?.Dispose();
                                        expandedPixels?.Dispose();
                                    }
                                FrameProcessingComplete:
                                    if (replayAlignedFrames)
                                    {
                                        indexImage = 0;
                                        indexRobotPose = 1;
                                    }
                                    else
                                    {
                                        indexImage++;
                                    }
                                }
                                if (!bTaskRun) 
                                    return;
                                if (stop) 
                                    return;
                            }

                            if (startReference != null && !runtimeImageParameterOffsets.ContainsKey(alignmentKey))
                            {
                                // 整段未匹配时补齐未检测记录，释放显示任务对本段结果的等待。
                                foreach (long pendingKey in dictImageKey)
                                {
                                    dictResult[pendingKey] = new BResult { Result = true };
                                    dictData[pendingKey] = new Data();
                                }
                                partResult = totalResult = false;
                                ShowMessage($"{item.Key} 第 {segmentIndex + 1} 段未找到涂胶对齐起点。"
                                    + (startMatcher == null ? "" : startMatcher.GetDiagnosticMessage()), LogType.ng);
                            }

                            if (!bTaskRun) 
                                return;
                            if (stop) 
                                return;
                        }
                    })));
                }
            }


            //初始化
            foreach (var item in camParam)
            {
                if (item.Value.Enable)
                {
                    indexResultShowDict[item.Key] = 0;
                }
            }
            Dictionary<string, CamParam> camParamTmp = camParam;
            var mapper = set.mapper;
            var cutSets = set.CutSets;

            //启动每帧的拍照结果显示任务
            taskShow2D = Task.Run((Action)(() =>
            {



                //var dictCamCenter3DPose = CamCenter3DPoseDict[item.Key][indexImageCutProcessDict[item.Key]];

                //var dictResult = glueResultDict[item.Key][indexImageCutProcessDict[item.Key]];



                while (true)//分段循环
                {
                    int shownSegment = indexResultShowDict[camParamTmp.Keys.First(camera => camParamTmp[camera].Enable)];
                    if (shownSegment >= cutSets.Count) return;
                    if (cutSets[shownSegment].UseLaserSectionFusion)
                    {
                        while (!completedFusionSegments.ContainsKey(shownSegment))
                        {
                            if (!bRobotRun || !bTaskRun || stop) return;
                            Thread.Sleep(10);
                        }
                        foreach (var camera in camParamTmp.Where(camera => camera.Value.Enable))
                            indexResultShowDict[camera.Key] = shownSegment + 1;
                        continue;
                    }
                    int indexImage = 0;
                    bool bRun = true;
                    while (bRun)//段内循环
                    {

                        bool bAdd = false;
                        long imageKey = 0;
                        if (glueResultDict[camParamTmp.Keys.ToArray()[0]].Count > indexResultShowDict[camParamTmp.Keys.ToArray()[0]] &&
                        glueResultDict[camParamTmp.Keys.ToArray()[0]][indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].Count > indexImage)//有新增结果,因为相机1一定会启用，这里用相机1来判断
                        {
                            //判断是否所有相机结果都出来了
                            bool isAllFinish = true;
                            foreach (var item in camParamTmp)
                            {
                                bool CamEnabled = item.Key == "Cam1" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[0] :
                                    item.Key == "Cam2" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[1] :
                                    item.Key == "Cam3" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[2] :
                                    cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[3];

                                if (CamEnabled)
                                {
                                    if (glueResultDict[item.Key][indexResultShowDict[item.Key]].Count <= indexImage)
                                    {
                                        isAllFinish = false;
                                    }
                                }
                            }

                            if (isAllFinish)//有新增姿态
                            {

                                bAdd = true;
                            }
                            else
                            {
                                if (!bRobotRun)//退出条件
                                {
                                    return;
                                }
                                Thread.Sleep(10);
                            }
                        }
                        else//没有新增图片
                        {
                            //判断是否所有相机都跑完了
                            bool isAllFinish = true;
                            foreach (var item in camParamTmp)
                            {
                                bool CamEnabled = item.Key == "Cam1" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[0] :
                                    item.Key == "Cam2" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[1] :
                                    item.Key == "Cam3" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[2] :
                                    cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[3];

                                if (CamEnabled)
                                {
                                    if (indexImageCut <= indexResultShowDict[item.Key])
                                    {
                                        isAllFinish = false;
                                    }
                                }
                            }
                            if (isAllFinish)//进入下一段条件
                            {
                                foreach (var item in camParamTmp)
                                {
                                    bool CamEnabled = item.Key == "Cam1" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[0] :
                                        item.Key == "Cam2" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[1] :
                                        item.Key == "Cam3" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[2] :
                                        cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[3];

                                    if (CamEnabled)
                                    {
                                        indexResultShowDict[item.Key]++;

                                        if (indexResultShowDict[camParamTmp.Keys.ToArray()[0]] >= cutSets.Count)
                                        {
                                            return; //所有分段完成
                                        }
                                    }
                                }
                                bRun = false;
                            }
                            else
                            {
                                if (!bRobotRun)//退出条件
                                {
                                    return;
                                }
                            }
                            Thread.Sleep(10);
                        }

                        if (bAdd)
                        {
                            //更新结果列表
                            foreach (var item in camParamTmp)
                            {
                                bool CamEnabled = item.Key == "Cam1" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[0] :
                                    item.Key == "Cam2" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[1] :
                                    item.Key == "Cam3" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[2] :
                                    cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[3];

                                if (CamEnabled)
                                {
                                    var dictImageKey = ImageKeys[item.Key][indexResultShowDict[item.Key]];

                                    imageKey = dictImageKey[indexImage];
                                    var bResult = glueResultDict[item.Key][indexResultShowDict[item.Key]][imageKey];
                                    int parameterId = GetRuntimeParameterId(item.Key, indexResultShowDict[item.Key], indexImage,
                                        set_copy.CutSets[indexResultShowDict[item.Key]].ImageNum);
                                    string resultText = parameterId < 0 ? "未检测" : bResult.Result ? "OK" : "NG";

                                    //加个延迟显示
                                    while (mainModel.ImageResultRecords.Count<= dataGridViewImageListRowsStartPoint[indexImageCut] + indexImage)
                                    {
                                        if (!bRobotRun)//退出条件
                                        {
                                            return;
                                        }
                                        Thread.Sleep(10);
                                    }

                                    //结果列表颜色
                                    switch (item.Key)
                                    {
                                        case "Cam1":
                                            mainModel.ImageResultRecords[dataGridViewImageListRowsStartPoint[indexImageCut] + indexImage].Cam1Result = resultText;
                                            break;
                                        case "Cam2":
                                            mainModel.ImageResultRecords[dataGridViewImageListRowsStartPoint[indexImageCut] + indexImage].Cam2Result = resultText;
                                            break;
                                        case "Cam3":
                                            mainModel.ImageResultRecords[dataGridViewImageListRowsStartPoint[indexImageCut] + indexImage].Cam3Result = resultText;
                                            break;
                                        case "Cam4":
                                            mainModel.ImageResultRecords[dataGridViewImageListRowsStartPoint[indexImageCut] + indexImage].Cam4Result = resultText;
                                            break;
                                    }
                                }
                            }
                            


                            // 更新2d轨迹
                            bool showResult = true;//显示结果，根据当前帧的所有相机检测结果来判断

                            double row = 0, col = 0, angle = 0;
                            bool hasTrajectoryPosition = false;
                            //添加结果判断和显示功能
                            var cutSet = set_copy.CutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]];

                            foreach (var item in camParamTmp)
                            {

                                bool CamEnabled = item.Key == "Cam1" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[0] :
                                    item.Key == "Cam2" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[1] :
                                    item.Key == "Cam3" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[2] :
                                    cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[3];

                                if (CamEnabled)
                                {
                                    //判断结果
                                    var dictImageKey = ImageKeys[item.Key][indexResultShowDict[item.Key]];

                                    imageKey = dictImageKey[indexImage];
                                    if (!glueResultDict[item.Key][indexResultShowDict[item.Key]][imageKey].Result)
                                    {
                                        showResult = false;
                                        break;
                                    }

                                }
                            }

                            string referenceCamera = camParamTmp.Keys.FirstOrDefault(camera => camParamTmp[camera].Enable
                                && cutSet.CamEnabled[int.Parse(camera.Substring(3)) - 1]);
                            int referenceParameterId = referenceCamera == null ? -1
                                : GetRuntimeParameterId(referenceCamera, indexResultShowDict[referenceCamera], indexImage, cutSet.ImageNum);
                            int indexCross = referenceParameterId - cutSet.StartImageIndex;
                            int setCount = cutSet.EndImageIndex - cutSet.StartImageIndex + 1;

                            if (referenceParameterId >= 0 && indexCross >= 0 && indexCross < setCount)
                            {
                                if (mapper.isCalib())
                                {
                                    foreach (var item in camParamTmp)
                                    {
                                        bool CamEnabled = item.Key == "Cam1" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[0] :
                                            item.Key == "Cam2" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[1] :
                                            item.Key == "Cam3" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[2] :
                                            cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[3];

                                        if (CamEnabled)
                                        {

                                            var dictImageKey = ImageKeys[item.Key][indexResultShowDict[item.Key]];

                                            imageKey = dictImageKey[indexImage];

                                            if (!CamCenter3DPoseDict[item.Key][indexResultShowDict[item.Key]].TryGetValue(imageKey, out var dictCamCenter3DPose)) continue;

                                            double[] _3dPose = new double[3] { dictCamCenter3DPose.x, dictCamCenter3DPose.y, dictCamCenter3DPose.z, };
                                            double[] _2dPoint = mapper.To2D(_3dPose);

                                            row = _2dPoint[1];
                                            col = _2dPoint[0];
                                            angle = 45;
                                            hasTrajectoryPosition = true;
                                        }
                                    }


                                }
                                else
                                {
                                    row = rowss[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]][indexCross];
                                    col = colss[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]][indexCross];
                                    angle = angless[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]][indexCross];
                                    hasTrajectoryPosition = true;

                                }
                            }

                            if (hasTrajectoryPosition)
                            {
                                // 二维结果按正在绘制的段写入，避免处理线程已前进到下一段时黄点关联错位。
                                var position = new System.Windows.Point(col, row);
                                foreach (var item in camParamTmp)
                                {
                                    bool CamEnabled = item.Key == "Cam1" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[0] :
                                        item.Key == "Cam2" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[1] :
                                        item.Key == "Cam3" ? cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[2] :
                                        cutSets[indexResultShowDict[camParamTmp.Keys.ToArray()[0]]].CamEnabled[3];

                                    if (CamEnabled)
                                    {

                                        int segmentIndex = indexResultShowDict[item.Key];
                                        imageKey = ImageKeys[item.Key][segmentIndex][indexImage];
                                        var segmentPoints = glue2DCheckPoint[item.Key][segmentIndex];
                                        lock (segmentPoints)
                                            segmentPoints.Add(imageKey, position);
                                    }
                                }
                                hWindowNumericalModelDiagramDispCross(row, col, angle, cutSet.Size,
                                    showResult ? Colors.Green : Colors.Red, (indexResultShowDict[referenceCamera], indexImage));
                            }

                            indexImage++;

                        }
                        if (!bTaskRun) return;
                        if (stop) return;
                    }

                   

                    // 胶长结果显示


                    if (!bTaskRun) return;
                    if (stop) return;
                }



            }));



            ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.ImageProcessingTaskStartupCompleted);

            ////输出运行中信号
            //if (!Write(DO.Running, true)) return;
            //ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.输出Running信号"));
            //if (!Write(DO.Ready, false)) return;
            //ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.关闭Ready信号"));

            return true;
        }

        /// <summary>
        /// 将仿真文件中的位姿按原录制顺序提供给图像处理任务。融合仿真直接发布已录制的样本，使任务在拍图过程中即可按时间键插值。
        /// </summary>
        /// <param name="keys">录制的递增时间键序列，单位与仿真图像时间键一致，长度已与位姿序列核对。</param>
        /// <param name="poses">与时间键逐项对应的有效机器人位姿，由录制文件解析获得，可与时间键一同为空序列。</param>
        /// <param name="hasFusionSections">本轮包含融合段时连续发布，否则按原有 20 毫秒间隔回放。</param>
        /// <remarks>由当轮唯一的位姿任务调用。先写入位姿再发布对应时间键，保证并发读者看到时间键时能读到对应位姿；收到停止请求时结束发布。</remarks>
        private void PublishRecordedRobotPoses(IList<long> keys, IList<PoseParameters> poses, bool hasFusionSections)
        {
            int count = keys.Count;
            for (int i = 0; i < count && bRobotRun && !stop; i++)
            {
                robotPoseValues.Add(poses[i]);
                robotPoseKeys.Add(keys[i]);
                if (!hasFusionSections)
                    Thread.Sleep(20);
            }
        }

        /// <summary>将已判为 NG 的帧加入本轮归档队列，同时投递相机列的界面更新。</summary>
        /// <param name="runNgImages">生产该帧的检测轮次队列，可以由多个相机任务并发写入。</param>
        /// <param name="frame">已写完检测数据的 NG 帧定位记录。</param>
        /// <remarks>由检测任务调用；当界面处理回调时已进入下一轮，跳过旧轮次的显示更新。</remarks>
        private void RegisterNgImage(ConcurrentQueue<NgImageResultRecord> runNgImages, NgImageResultRecord frame)
        {
            runNgImages.Enqueue(frame);
            System.Windows.Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (ReferenceEquals(currentNgImages, runNgImages))
                    mainModel.AddNgImageResult(frame);
            }));
        }

        /// <summary>
        /// 保存单帧 NG 结果图所需的绘图输入。轮廓、胶区域和外接矩形拥有独立副本，
        /// 检测主流程释放原矩阵后，后台仍可使用本帧的测量数据和检测参数生成 PNG。
        /// </summary>
        /// <remarks>构造后图像及判定数据只读。入队后由保存线程独占使用并释放，未移交时由创建方释放。</remarks>
        private sealed class NgInspectionImage : IDisposable
        {
            /// <summary>相机、检测段、帧号和采集时间键，用于关联原图及命名。</summary>
            public readonly NgImageResultRecord Frame;
            /// <summary>提供画布的物理尺寸及坐标缩放倍数。</summary>
            private readonly CutSet cutSet;
            /// <summary>本帧采用运动横截面投影坐标时为 true，用于还原归档图的画布偏移。</summary>
            private readonly bool projected;
            /// <summary>本帧检测参数，提供各检测项和上下限。</summary>
            private readonly ImageSet imageSet;
            /// <summary>本帧测量数据和诊断信息，归档期间按只读使用。</summary>
            private readonly Data data;
            /// <summary>本帧总体和分项判定，用于生成结果文字及颜色。</summary>
            private readonly BResult result;
            /// <summary>独立持有的轮廓点矩阵，未检出轮廓时为空。</summary>
            private readonly Mat contour;
            /// <summary>独立持有的胶区域点矩阵，未检出胶区域时为空。</summary>
            private readonly Mat region;
            /// <summary>独立持有的胶区域外接矩形，未获得有效矩形时为空。</summary>
            private readonly Mat rectangle;

            /// <summary>在检测数据稳定后创建待归档记录，仅复制本帧实际存在的轮廓和区域矩阵。</summary>
            /// <param name="frame">本帧的相机和采集位置标识。</param>
            /// <param name="cutSet">本帧所属的检测段和画布配置，归档期间只读。</param>
            /// <param name="imageSet">本帧对齐后采用的检测配置，归档期间只读。</param>
            /// <param name="data">检测任务已写完的测量数据及诊断，归档期间只读。</param>
            /// <param name="result">检测任务已写完的判定，归档期间只读。</param>
            /// <param name="contour">检测模型持有的轮廓矩阵，可以为空；由创建方保证调用期间有效。</param>
            /// <param name="region">检测模型持有的胶区域矩阵，可以为空；由创建方保证调用期间有效。</param>
            /// <param name="rectangle">检测模型持有的外接矩形矩阵，可以为空；由创建方保证调用期间有效。</param>
            /// <param name="projected">轮廓采用运动横截面投影坐标时为 true，绘图时加上截面附加偏移。</param>
            /// <remarks>矩阵复制失败时先释放已经取得的副本，再传播异常。</remarks>
            public NgInspectionImage(NgImageResultRecord frame, CutSet cutSet, ImageSet imageSet, Data data, BResult result,
                Mat contour, Mat region, Mat rectangle, bool projected)
            {
                Frame = frame;
                this.cutSet = cutSet;
                this.projected = projected;
                this.imageSet = imageSet;
                this.data = data;
                this.result = result;
                try
                {
                    this.contour = contour?.Clone();
                    this.region = region?.Clone();
                    this.rectangle = rectangle?.Clone();
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            /// <summary>使用本帧的轮廓坐标模式和判定绘制带叠加标注的 PNG，使存图与结果页的画布偏移一致。</summary>
            /// <param name="path">待创建的 PNG 完整路径，父目录必须已创建。</param>
            /// <exception cref="IOException">结果图文件创建或写入失败。</exception>
            /// <remarks>由存图线程调用，绘制结束前不得释放本帧矩阵。</remarks>
            public void Save(string path)
            {
                var offset = LaserSectionFusion.GetSectionDisplayOffset(cutSet, projected);
                GlobalVarAndFunc.SaveNgInspectionImage(path, cutSet, imageSet, contour, region, rectangle, data, result, offset.X, offset.Y);
            }

            /// <summary>释放本记录独立持有的轮廓和区域矩阵；在所有读图操作结束后调用。</summary>
            public void Dispose()
            {
                contour?.Dispose();
                region?.Dispose();
                rectangle?.Dispose();
            }
        }

        /// <summary>
        /// 封装同一轮的原图、NG 结果及机器人位姿，包含后台定位归档所需的原图目录和 VIN。
        /// </summary>
        /// <remarks>入队后数据只供保存线程读取，写入退出后由后台释放原图和 NG 绘图矩阵。</remarks>
        private sealed class InspectionImageSaveBatch
        {
            /// <summary>该产品的输出目录，保留相机、分段及位姿文件的原有相对路径。</summary>
            public readonly string BasePath;
            /// <summary>入队时记录的产品 VIN，用于后台日志归属。</summary>
            public readonly string Vin;
            /// <summary>为 true 时位姿 XML 包含第七轴角度 R7。</summary>
            public readonly bool SevenAxis;
            /// <summary>按相机、分段、时间索引的整批原图；保存任务独占释放责任。</summary>
            public readonly InspectionImages Images;
            /// <summary>已经分配独立绘图矩阵的 NG 帧，集合为空时无需生成 NG 目录。</summary>
            public readonly IReadOnlyList<NgInspectionImage> NgImages;
            /// <summary>与 PoseValues 按索引对应的机器人位姿采样时间键。</summary>
            public readonly SynchronizedList<long> PoseKeys;
            /// <summary>保留原有序列化类型的本批位姿值，入队后不再写入。</summary>
            public readonly SynchronizedList<PoseParameters> PoseValues;

            /// <summary>记录待移交的原图、NG 帧、位姿和输出信息，由批次持有各集合引用。</summary>
            /// <param name="basePath">该批次的保存根目录，由后台创建。</param>
            /// <param name="vin">本轮检测的 VIN，用于保存日志。</param>
            /// <param name="sevenAxis">本轮相机是否采用七轴位姿格式。</param>
            /// <param name="images">采集和检测已结束的原图集合，入队成功后交由后台释放。</param>
            /// <param name="ngImages">待生成 NG 结果图的帧集合，允许为空集合，入队成功后交由后台释放。</param>
            /// <param name="poseKeys">停止采集后的位姿时间键集合，入队后由批次持有。</param>
            /// <param name="poseValues">与时间键顺序对应的位姿集合，入队后由批次持有。</param>
            public InspectionImageSaveBatch(string basePath, string vin, bool sevenAxis, InspectionImages images,
                IReadOnlyList<NgInspectionImage> ngImages, SynchronizedList<long> poseKeys, SynchronizedList<PoseParameters> poseValues)
            {
                BasePath = basePath;
                Vin = vin;
                SevenAxis = sevenAxis;
                Images = images;
                NgImages = ngImages;
                PoseKeys = poseKeys;
                PoseValues = poseValues;
            }
        }

        /// <summary>
        /// 将当前产品的原图、NG 绘图数据和位姿集合按批移交给后台队列，保留各张结果对应的画布坐标模式。
        /// 在锁内完成入队和原图集合交换，NG 帧的独立矩阵允许界面继续访问原检测结果。
        /// </summary>
        /// <param name="basePath">本轮检测的输出根目录，后台创建；应为合法的文件系统路径。</param>
        /// <param name="vin">本轮产品的 VIN，随后用于记录保存结果。</param>
        /// <param name="sevenAxis">为 true 时使用含 R7 的七轴位姿 XML，否则使用六轴格式。</param>
        /// <remarks>仅由检测主线程在本轮生产者和原图使用者结束后调用。入队失败时释放 NG 副本，原图仍由检测流程管理。</remarks>
        private void EnqueueInspectionImageSave(string basePath, string vin, bool sevenAxis)
        {
            var nextImages = new InspectionImages();
            var nextPoseKeys = new SynchronizedList<long>();
            var nextPoseValues = new SynchronizedList<PoseParameters>();
            var ngImages = new List<NgInspectionImage>();
            try
            {
                foreach (var frame in currentNgImages)
                {
                    try
                    {
                        string camera = frame.CameraKey;
                        int segment = frame.SegmentIndex;
                        long key = frame.ImageKey;
                        var cutSet = sets[car.Name].CutSets[segment];
                        var imageSets = cutSet.imageSet[camera[3] - '1'];
                        int parameterId = GetRuntimeParameterId(camera, segment, frame.ImageIndex, Math.Min(cutSet.ImageNum, imageSets.Count));
                        outLineDict[camera][segment].TryGetValue(key, out Mat contour);
                        glueRegionDict[camera][segment].TryGetValue(key, out Mat region);
                        glueSmallRectRegionDict[camera][segment].TryGetValue(key, out Mat rectangle);
                        var plot = GetResultPlotSettings(camera, segment, key, imageSets[parameterId]);
                        ngImages.Add(new NgInspectionImage(frame, cutSet, plot.Settings,
                            glueDataDict[camera][segment][key], glueResultDict[camera][segment][key], contour, region, rectangle, plot.Projected));
                    }
                    catch (Exception ex)
                    {
                        ShowMessage($"NG 结果图准备失败（{frame.CameraKey}/{frame.SegmentIndex}/{frame.ImageIndex}）：{ex}", LogType.ng);
                    }
                }

                var batch = new InspectionImageSaveBatch(basePath, vin, sevenAxis, Images, ngImages, robotPoseKeys, robotPoseValues);
                lock (imageSaveLock)
                {
                    // 后台拿到队列锁前完成交接；启动或入队失败时仍由检测流程管理原图。
                    if (imageSaveWorker == null)
                        imageSaveWorker = Task.Run(ProcessInspectionImageSaves);
                    imageSaveQueue.Enqueue(batch);
                    Images = nextImages;
                    robotPoseKeys = nextPoseKeys;
                    robotPoseValues = nextPoseValues;
                }
            }
            catch
            {
                foreach (var image in ngImages)
                    image.Dispose();
                throw;
            }
        }

        /// <summary>取得负责处理队列的后台任务，供检测流程退出时等待所有已移交批次保存和释放结束。</summary>
        /// <returns>当前后台任务；队列和正在处理的批次都已结束时返回已完成任务。</returns>
        /// <remarks>调用方须先停止提交新批次，再从检测线程等待，避免阻塞 WPF 的 Dispatcher。</remarks>
        private Task WaitForInspectionImageSavesAsync()
        {
            lock (imageSaveLock)
            {
                return imageSaveWorker ?? Task.CompletedTask;
            }
        }

        /// <summary>依次处理产品批次，在锁外保存原图和 NG 结果图，结束后分别释放其矩阵。</summary>
        /// <remarks>同一模型只有一个消费者；每批原图可并行写入。一类图像失败时仍尝试保存另一类，并继续处理后续批次。</remarks>
        private void ProcessInspectionImageSaves()
        {
            while (true)
            {
                InspectionImageSaveBatch batch;
                lock (imageSaveLock)
                {
                    if (imageSaveQueue.Count == 0)
                    {
                        imageSaveWorker = null;
                        return;
                    }
                    batch = imageSaveQueue.Dequeue();
                }

                WriteInspectionImageSaveLog(batch, _3DLaserGlueInspection.Resources.LanguageDict.StartSavingImages, LogType.normal);
                bool saved = true;
                try
                {
                    try
                    {
                        SaveInspectionImages(batch);
                    }
                    finally
                    {
                        DisposeInspectionImages(batch.Images);
                    }
                }
                catch (Exception ex)
                {
                    saved = false;
                    WriteInspectionImageSaveLog(batch, _3DLaserGlueInspection.Resources.LanguageDict.ImageStorageException + ex, LogType.ng);
                }
                try
                {
                    try
                    {
                        SaveNgInspectionImages(batch);
                    }
                    finally
                    {
                        foreach (var image in batch.NgImages)
                            image.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    saved = false;
                    WriteInspectionImageSaveLog(batch, $"NG 结果图保存失败：{ex}", LogType.ng);
                }
                if (saved)
                    WriteInspectionImageSaveLog(batch, _3DLaserGlueInspection.Resources.LanguageDict.ImageStorageCompleted, LogType.normal);
            }
        }

        /// <summary>
        /// 在产品的日期_NG 目录下保存带检测标注的 PNG，直接复用本批原图的末级目录名，
        /// 使两处的检测时间、VIN 和整件判定一致；逐帧生成以控制离屏画布内存。
        /// </summary>
        /// <param name="batch">正在归档的批次；原图路径应包含产品、日期和本批目录，NG 帧可以为空集合。</param>
        /// <exception cref="IOException">无法创建 NG 输出目录。</exception>
        /// <exception cref="AggregateException">一张或多张结果图写入失败，内部异常保留路径和原因。</exception>
        /// <remarks>由后台保存线程调用；单帧保存失败时记录原因并继续处理其余帧，文件名包含批次标识以保留复检图片。</remarks>
        private void SaveNgInspectionImages(InspectionImageSaveBatch batch)
        {
            if (batch.NgImages.Count == 0)
                return;

            var rawDirectory = new DirectoryInfo(batch.BasePath);
            var dateDirectory = rawDirectory.Parent;
            string output = System.IO.Path.Combine(dateDirectory.Parent.FullName, dateDirectory.Name + "_NG", rawDirectory.Name);
            Directory.CreateDirectory(output);
            string batchId = DateTime.Now.ToString("HH_mm_ss", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N");
            var failures = new List<Exception>();
            foreach (var image in batch.NgImages)
            {
                var frame = image.Frame;
                string path = System.IO.Path.Combine(output, $"{batchId}_{frame.CameraKey}_{frame.SegmentIndex}_{frame.ImageIndex}_{frame.ImageKey:000000000000}.png");
                try
                {
                    image.Save(path);
                }
                catch (Exception ex)
                {
                    failures.Add(new IOException($"图片保存失败：{path}", ex));
                }
            }

            if (failures.Count > 0)
                throw new AggregateException(failures);
        }

        /// <summary>记录后台保存进度，使用入队时的 VIN 和路径标识批次，并异步更新界面日志。</summary>
        /// <param name="batch">正在处理的保存批次，用其 VIN 和路径定位原图。</param>
        /// <param name="message">保存开始、完成或包含异常详情的失败消息。</param>
        /// <param name="type">日志级别，失败使用 NG，写入运行日志及错误日志。</param>
        /// <remarks>不依赖当前检测 VIN，不等待界面更新。日志不可写时保留诊断信息，避免阻止下一批保存。</remarks>
        private void WriteInspectionImageSaveLog(InspectionImageSaveBatch batch, string message, LogType type)
        {
            string entry = $"[VIN:{batch.Vin}][ThreadId:{Thread.CurrentThread.ManagedThreadId}][存图:{batch.BasePath}] {message}";
            try
            {
                PublishLog(entry, type, true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("{0}\r\n记录存图日志失败：{1}", entry, ex);
            }
        }

        /// <summary>按原目录和 PNG 参数保存单个批次，以最多四路并发写图，全部图片成功后再写原有格式的三份位姿文件。</summary>
        /// <param name="batch">由后台独占的图片与位姿批次，方法返回或抛出前必须保持有效。</param>
        /// <remarks>仅借用本批原图进行读取，不释放图像。并行操作结束后才返回或抛出，文件流均在方法内部关闭。</remarks>
        /// <exception cref="IOException">创建目录、写入文件失败，或 OpenCV 报告无法写入图片。</exception>
        /// <exception cref="AggregateException">一张或多张图片的并行写入失败，内部异常包含原因。</exception>
        /// <exception cref="InvalidOperationException">位姿 XML 序列化失败。</exception>
        /// <exception cref="System.Runtime.Serialization.SerializationException">位姿二进制序列化失败。</exception>
        private static void SaveInspectionImages(InspectionImageSaveBatch batch)
        {
            string basePath = batch.BasePath;
            Directory.CreateDirectory(basePath);
            var imageFiles = new List<KeyValuePair<string, Mat>>();
            foreach (var camValue in batch.Images)
            {
                for (int i = 0; i < camValue.Value.Count; i++)
                {
                    var segmentImages = camValue.Value[i];
                    if (segmentImages.Count == 0)
                    {
                        continue;
                    }

                    string imageDirectory = $"{basePath}\\{i}\\{camValue.Key}";
                    Directory.CreateDirectory(imageDirectory);
                    foreach (var image in segmentImages)
                    {
                        imageFiles.Add(new KeyValuePair<string, Mat>(
                            $"{imageDirectory}\\{image.Key:000000000000}.png", image.Value));
                    }
                }
            }

            // 按图片分配工作，单相机、单分段也能并行；只读原图，避免逐张克隆带来的内存开销。
            Parallel.ForEach(imageFiles, new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount))
            }, image =>
            {
                if (!Cv2.ImWrite(image.Key, image.Value))
                {
                    throw new IOException($"图片保存失败：{image.Key}");
                }
            });

            using (FileStream stream = new FileStream($"{basePath}\\robotPoseKeys.xml", FileMode.Create))
            {
                new XmlSerializer(batch.PoseKeys.GetType()).Serialize(stream, batch.PoseKeys);
            }
            using (FileStream stream = new FileStream($"{basePath}\\robotPoseValues.xml", FileMode.Create))
            {
                // 保留六轴的七个字段、七轴的八个字段及原有排列，兼容历史模拟读取。
                List<double[]> pose = new List<double[]>();
                foreach (var poseKey in batch.PoseValues)
                {
                    pose.Add(batch.SevenAxis
                        ? new double[] { poseKey.x, poseKey.y, poseKey.z, poseKey.rx, poseKey.ry, poseKey.rz, poseKey.R7, poseKey.PoseType }
                        : new double[] { poseKey.x, poseKey.y, poseKey.z, poseKey.rx, poseKey.ry, poseKey.rz, poseKey.PoseType });
                }
                new XmlSerializer(pose.GetType()).Serialize(stream, pose);
            }
            using (FileStream stream = new FileStream($"{basePath}\\robotPoseValues", FileMode.Create))
            {
                new BinaryFormatter().Serialize(stream, batch.PoseValues);
            }
        }

        /// <summary>释放给定批次中每张原图的非托管内存，供未移交的检测数据和已移交的保存批次共用。</summary>
        /// <param name="images">由调用方独占清理的原图集合，可以为空集合；其中的 Mat 在调用后不再可用。</param>
        /// <remarks>调用方必须等待采集回调及该集合的所有使用者结束。方法只释放 Mat，不更换集合或更新界面。</remarks>
        private static void DisposeInspectionImages(InspectionImages images)
        {
            foreach (var item in images.Values)
            {
                foreach (var item2 in item)
                {
                    foreach (var item3 in item2.Values)
                    {
                        item3?.Dispose();
                    }
                }
            }
        }

        /// <summary>清理上一轮检测资源和界面结果；释放帧数据之前，先清除该轮轨迹点选、NG 列表和自动截面来源。</summary>
        /// <remarks>检测主线程在上一轮检测任务结束后调用。与 UI 线程同步清除显示来源，等正在绘制的截面退出后再释放轮廓；已移交的矩阵由保存队列管理。</remarks>
        private void clearData()
        {
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                trajectoryFrames.Clear();
                Volatile.Write(ref latestFusionDisplayFrame, null);
                currentNgImages = new ConcurrentQueue<NgImageResultRecord>();
                mainModel.NgImageResultRecords.Clear();
            });

            #region 清除数据
            DisposeInspectionImages(Images);
            foreach (var item in outLineDict.Values)
            {
                foreach (var item2 in item)
                {
                    foreach (var item3 in item2.Values)
                    {
                        item3?.Dispose();
                    }
                }
            }
            foreach (var item in glueRegionDict.Values)
            {
                foreach (var item2 in item)
                {
                    foreach (var item3 in item2.Values)
                    {
                        item3?.Dispose();
                    }
                }
            }
            foreach (var item in glueSmallRectRegionDict.Values)
            {
                foreach (var item2 in item)
                {
                    foreach (var item3 in item2.Values)
                    {
                        item3?.Dispose();
                    }
                }
            }
            robotPoseKeys.Clear();
            robotPoseValues.Clear();
            ImageKeys.Clear();
            Images.Clear();
            dataGridViewImageListRowsStartPoint.Clear();
            Robot3DPose.Clear();
            CamCenter3DPoseDict.Clear();

            ResultCenter3DPoint.Clear();


            Point3DXs.Clear();
            Point3DYs.Clear();
            Point3DZs.Clear();
            glueVols.Clear();
            outLineDict.Clear();
            glueRegionDict.Clear();
            glueSmallRectRegionDict.Clear();
            glueDataDict.Clear();
            glueResultDict.Clear();
            glue2DCheckPoint.Clear();
            indexImageCutProcessDict.Clear();

            indexResultShowDict.Clear();

            displaySize.Clear();
            tasks.Clear();


            glueLenthDict.Clear();
            glueLenthResultEndIDDict.Clear();
            glueLenthResultEndPoseDict.Clear();
            glueLenthResultStartIDDict.Clear();
            glueLenthResultStartPoseDict.Clear();


            #endregion
            //Invoke(new Action(() => { form3DShow.ClearCloud(); }));
            //清空结果
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                Clear3DPointControlEvent();
                DispClearHWindowControlEvent();
            });

            GC.Collect();

            System.Windows. Application.Current.Dispatcher.Invoke(() =>
            {
                mainModel.ImageResultRecords.Clear();
            });
        }

        /// <summary>将二维轨迹标记发布到 UI 线程，并在绘制检测结果时登记它对应的图片列表位置。</summary>
        /// <param name="row">标记中心的图像行坐标，单位为像素。</param>
        /// <param name="col">标记中心的图像列坐标，单位为像素。</param>
        /// <param name="angle">用于绘制标记的旋转角度，单位为度。</param>
        /// <param name="size">标记从中心到端点的距离，单位为图像像素。</param>
        /// <param name="color">轨迹标记的颜色。</param>
        /// <param name="trajectoryFrame">从零开始的检测段和采集帧索引；参考标记或无定位数据时为空。</param>
        /// <remarks>调用后由 Dispatcher 异步绘制及登记，避免界面在后台线程写入期间遍历点选集合。</remarks>
        private void hWindowNumericalModelDiagramDispCross(double row, double col, double angle, double size,
            System.Windows.Media.Color color, (int SegmentIndex, int ImageIndex)? trajectoryFrame = null)
        {
            //生成交叉图案
            System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                //Mat hXLDCont = new Mat();
                PointCollection Points1 = new PointCollection();
                PointCollection Points2 = new PointCollection();

                System.Windows.Point p1 = new System.Windows.Point(col + Math.Cos(angle / 180 * Math.PI) * size, row + Math.Sin(angle / 180 * Math.PI) * size);
                System.Windows.Point p2 = new System.Windows.Point(col + Math.Cos((angle + 180) / 180 * Math.PI) * size, row + Math.Sin((angle + 180) / 180 * Math.PI) * size);
                System.Windows.Point p3 = new System.Windows.Point(col + Math.Cos((angle + 90) / 180 * Math.PI) * size, row + Math.Sin((angle + 90) / 180 * Math.PI) * size);
                System.Windows.Point p4 = new System.Windows.Point(col + Math.Cos((angle + 270) / 180 * Math.PI) * size, row + Math.Sin((angle + 270) / 180 * Math.PI) * size);
                Points1.Add(p1);
                Points1.Add(p2);
                Points2.Add(p3);
                Points2.Add(p4);

                //DispPolylineHWindowNumericalModelDiagramEvent(Points1, color, 2);
                DispPolylineHWindowNumericalModelDiagramEvent(Points2, color, 2);
                if (trajectoryFrame.HasValue)
                    trajectoryFrames.Add((new System.Windows.Point(col, row), trajectoryFrame.Value));
                //hXLDCont.Dispose();
            }
            ));




        }
        private void hWindowNumericalModelDiagramDispCross(List<double> rows, List<double> cols, List<double> angles, int indexImage, CutSet cutSet, System.Windows.Media.Color color)
        {
            int indexCross = indexImage - cutSet.StartImageIndex;
            if (indexCross >= 0 && indexCross < angles.Count)
            {
                hWindowNumericalModelDiagramDispCross(rows[indexCross], cols[indexCross], angles[indexCross], cutSet.Size, color);
            }
        }



        public void ShowMessage(
            string message,
            [CallerMemberName] string callerMemberName = "",
            [CallerFilePath] string callerFilePath = "",
            [CallerLineNumber] int callerLineNumber = 0)
        {
            ShowMessage(message, LogType.normal, callerMemberName, callerFilePath, callerLineNumber);
        }

        object olock = new object();

        /// <summary>
        /// 为消息添加 VIN、线程和调用位置，按日志类型更新界面记录，再写入按日期划分的运行日志。
        /// 警告和 NG 同时沿用原有 Error.log 记录方式。
        /// </summary>
        /// <param name="message">待记录的业务消息，不会被作为格式字符串解析。</param>
        /// <param name="type">日志类型，用于界面分类、警告前缀和错误文件分流。</param>
        /// <param name="callerMemberName">调用成员名，默认由编译器提供，也可由包装方法传入原始调用位置。</param>
        /// <param name="callerFilePath">调用源码路径，默认由编译器提供；日志只保留文件名。</param>
        /// <param name="callerLineNumber">调用源码行号，默认由编译器提供，包装调用可保持默认值 0。</param>
        /// <remarks>可从工作线程调用，但会同步等待应用 Dispatcher 更新 UI；文件写入通过 olock 串行执行，运行日志 I/O 异常按原有方式传播。</remarks>
        public void ShowMessage(
            string message,
            LogType type,
            [CallerMemberName] string callerMemberName = "",
            [CallerFilePath] string callerFilePath = "",
            [CallerLineNumber] int callerLineNumber = 0)
        {
            message = ProcessMessage(message, type, callerMemberName, callerFilePath, callerLineNumber);
            PublishLog(message, type, false);
        }

        /// <summary>将已经格式化的日志写入日志文件并显示在主窗口，供同步运行日志和后台归档进度共用。</summary>
        /// <param name="message">带有该次操作上下文的日志文本。</param>
        /// <param name="type">日志级别，决定界面标记和日志文件分流。</param>
        /// <param name="asyncUi">为 true 时只异步通知仍在运行的界面，适用于退出时需要等待的后台任务；否则沿用同步更新。</param>
        /// <remarks>界面集合只在 Dispatcher 上访问。文件 IO 异常由调用方处理。</remarks>
        private void PublishLog(string message, LogType type, bool asyncUi)
        {
            DateTime dateTime = DateTime.Now;


            LogRecord logRecord = new LogRecord();
            logRecord.LogTime = dateTime.ToString("G");
            logRecord.LogInfo = message;

            switch (type)
            {
                case LogType.normal:
                    logRecord.LogResult = "normal";
                    break;
                case LogType.ok:
                    logRecord.LogResult = "ok";

                    break;
                case LogType.ng:
                    logRecord.LogResult = "ng";

                    break;
                case LogType.warn:
                    logRecord.LogResult = "warn";

                    break;
                default:
                    break;
            }
            Action publishToUi = () =>
            {
                while (mainModel.LogRecords.Count > 10000)
                    //while (mainModel.LogRecords.Count > 0)
                {
                    mainModel.LogRecords.RemoveAt(mainModel.LogRecords.Count - 1);
                }
                mainModel.LogRecords.Insert(0, logRecord);
            };

            if (asyncUi)
            {
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
                {
                    dispatcher.BeginInvoke(publishToUi);
                }
            }
            else
            {
                System.Windows.Application.Current.Dispatcher.Invoke(publishToUi);
            }

            WriteLog(message, type, dateTime);
        }

        /// <summary>
        /// 将已经格式化的消息按指定时间写入 RunLog/yyyy-MM-dd.log，保留 PI 收发事件的实际时间。
        /// 不访问 UI；警告和 NG 另写 Error.log，沿用既有错误日志兼容处理。
        /// </summary>
        /// <param name="message">已经添加所需前缀的日志内容；本方法不会再次格式化调用位置或 VIN。</param>
        /// <param name="type">日志类别；warn 和 ng 额外写入 Error.log，其他类别只写运行日志。</param>
        /// <param name="dateTime">记录对应的本地时间，用于选择日志日期和行首时间，PI 事件应传入事件 Timestamp。</param>
        /// <remarks>通过 olock 串行执行目录创建及文件追加，每次关闭文件句柄；运行日志的权限和 I/O 异常向调用方传播，Error.log 写入失败沿用原有忽略策略。</remarks>
        public void WriteLog(string message, LogType type, DateTime dateTime)
        {
            lock (olock)
            {
                string day = dateTime.ToString("yyyy-MM-dd");
                string time = dateTime.ToString("HH:mm:ss.fff");
                if (!Directory.Exists("RunLog"))
                {
                    Directory.CreateDirectory("RunLog");
                }
                using (StreamWriter writer = new StreamWriter("RunLog\\" + day + ".log", true))
                {
                    writer.WriteLine(time + " " + message);
                }
                if (type == LogType.ng || type == LogType.warn)
                {
                    try
                    {
                        File.AppendAllText("Error.log", dateTime.ToString("yyyy-MM-dd HH:mm:ss  ") + message + "\r\n\r\n");
                    }
                    catch { }
                }
            }

        }


        /// <summary>
        /// 在原始消息前添加当前运行 VIN、线程 ID 和调用位置，警告类别再添加 error 前缀。
        /// 将格式化与 UI 显示分离，供 PI 收发日志直接写文件复用。
        /// </summary>
        /// <param name="message">原始日志内容；允许为空，按字符串插值规则处理。</param>
        /// <param name="type">日志类型；仅 warn 会添加 error 前缀。</param>
        /// <param name="callerMemberName">调用成员名，省略时由编译器提供。</param>
        /// <param name="callerFilePath">调用文件路径，省略时由编译器提供；仅文件名进入日志。</param>
        /// <param name="callerLineNumber">调用行号，省略时由编译器提供，未提供有效位置时可为 0。</param>
        /// <returns>添加上下文后的日志字符串，不包含行首时间。</returns>
        /// <remarks>通过 runLogLock 读取 VIN 快照，不修改运行状态、不写文件或访问 UI，可从通讯线程调用。</remarks>
        public string ProcessMessage(string message, LogType type,
            [CallerMemberName] string callerMemberName = "",
            [CallerFilePath] string callerFilePath = "",
            [CallerLineNumber] int callerLineNumber = 0)
        {
            string idForLog;
            lock (runLogLock)
            {
                idForLog = currentRunID;
            }
            if (idForLog != null)
            {
                message = $"[VIN:{idForLog}] {message}";
            }

            int threadId = Thread.CurrentThread.ManagedThreadId;
            string callerFile = System.IO.Path.GetFileName(callerFilePath);
            string callerLocation = $"{callerFile}:{callerLineNumber} {callerMemberName}";
            message = $"[ThreadId:{threadId}][Caller:{callerLocation}] {message} ";

            if (type == LogType.warn)
            {
                message = "[error]" + message;
            }
            return message;
        }

        object olockShow = new object();
        bool showing = false;
        void ShowImageData(int showWidth, int showHeight, CutSet cutSet, Mat hXLDCont10mm)
        {
            if (!showing)
            {
                showing = true;
                try
                {
                    lock (olockShow)
                    {
                        using (Mat mat = Mat.Zeros((int)(showHeight * cutSet.scaleSize), (int)(showWidth * cutSet.scaleSize), MatType.CV_8UC3))
                        {
                            DispImageWithoutCloneHWindowControlEvent(GlobalVarAndFunc.ConvertMatToBitmapImage(mat));//扩画布
                        }

                        PointCollection points = new PointCollection();
                        for (int i = 0; i < hXLDCont10mm.Rows; i++)
                        {
                            System.Windows.Point point = new System.Windows.Point();
                            point.X = hXLDCont10mm.At<double>(i, 0);
                            point.Y = hXLDCont10mm.At<double>(i, 1);
                            points.Add(point);
                        }
                        DispPolylinejHWindowControlEvent(points, Colors.Gray);
                        //hWindowControl.DispImageWithoutClone(new HImage("byte", showWidth * 100, showHeight * 100));//扩画布
                        //hWindowControl.DispObj(hXLDCont10微米, null, "gray");
                    }
                }
                catch (Exception ex)
                {
                    System.Windows.MessageBox.Show(ex.ToString());
                }
                showing = false;
            }
        }

        void ShowImageData(int showWidth, int showHeight, Mat hXLDCont10mm, Mat hRegion, Mat hRegionSmallestRectangle2, Data data, BResult bResult,CutSet cutSet, double offsetX = 0, double offsetY = 0)
        {
            if (!showing)
            {
                showing = true;
                try
                {
                    lock (olockShow)
                    {
                        using (Mat mat = Mat.Zeros((int)(showHeight * cutSet.scaleSize), (int)(showWidth * cutSet.scaleSize), MatType.CV_8UC3))
                        {
                            DispImageWithoutCloneHWindowControlEvent(GlobalVarAndFunc.ConvertMatToBitmapImage(mat));//扩画布
                        }

                        PointCollection points = new PointCollection();
                        for (int i = 0; i < hXLDCont10mm.Rows; i++)
                        {
                            System.Windows.Point point = new System.Windows.Point();
                            point.X = hXLDCont10mm.At<double>(i, 0) + offsetX;
                            point.Y = hXLDCont10mm.At<double>(i, 1) + offsetY;
                            points.Add(point);
                        }
                        DispPolylinejHWindowControlEvent(points, Colors.Gray);
                        if (!hRegion.Empty())
                        {
                            PointCollection regionPoints = new PointCollection();
                            for (int i = 0; i < hRegion.Rows; i++)
                            {
                                System.Windows.Point point = new System.Windows.Point();
                                point.X = hRegion.At<double>(i, 0) + offsetX;
                                point.Y = hRegion.At<double>(i, 1) + offsetY;
                                regionPoints.Add(point);
                            }

                            DispPolygonjHWindowControlEvent(regionPoints, System.Windows.Media.Color.FromArgb(128, 255, 0, 0), "fill");
                            PointCollection regionSmallestRectangle2Points = new PointCollection();
                            for (int i = 0; i < hRegionSmallestRectangle2.Rows; i++)
                            {
                                System.Windows.Point point = new System.Windows.Point();
                                point.X = hRegionSmallestRectangle2.At<double>(i, 0) + offsetX;
                                point.Y = hRegionSmallestRectangle2.At<double>(i, 1) + offsetY;
                                regionSmallestRectangle2Points.Add(point);
                            }

                            DispPolygonjHWindowControlEvent(regionSmallestRectangle2Points, Colors.Blue, "margin");

                            string text = _3DLaserGlueInspection.Resources.LanguageDict.GlueHeight + $":{data.glueHeight:0.00}\r\n"
                               + GlobalVarAndFunc.GetGlueWidthLabel(data.glueWidthSide) + $":{data.glueWidth:0.00}\r\n"
                               + _3DLaserGlueInspection.Resources.LanguageDict.Area+ $":{data.glueArea:0.00}";
                            DispTextInImageHWindowControlEvent(text, Colors.White, (int)data.column + (int)(data.glueWidth / 2 * cutSet.scaleSize + offsetX),
                                (int)data.row + (int)(data.glueHeight / 2 * cutSet.scaleSize + offsetY));

                            //hWindowControl.DispTextInImage(text, data.row, data.column);
                            string textWindow1 = GlobalVarAndFunc.GetGlueWidthLabel(data.glueWidthSide) +":"+ (bResult.glueWidth ? "OK" : "NG");
                            string textWindow2 = _3DLaserGlueInspection.Resources.LanguageDict.GlueHeight + ":" + (bResult.glueHeight ? "OK" : "NG");
                            string textWindow3 = _3DLaserGlueInspection.Resources.LanguageDict.Area + ":" + (bResult.glueArea ? "OK" : "NG");
                            string textWindow = textWindow1 + "\r\n" + textWindow2 + "\r\n" + textWindow3;
                            DispTextInImageHWindowControlEvent(textWindow, Colors.White, 10, 10);

                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Windows.MessageBox.Show(ex.ToString());
                }
                showing = false;
            }
        }

    }







}

using _3DLaserGlueInspection.subForm;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.Serialization.Formatters.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenCvSharp;

using static _3DLaserGlueInspection.MainWindowModel;
using LiveCharts;
using System.Globalization;
using _3DLaserGlueInspection.Resources;


namespace _3DLaserGlueInspection
{

    /// <summary>
    /// 主窗口的交互逻辑，创建机器人与 PLC 通讯实例，连接图像显示和主流程，并提供参数入口。
    /// PI 收发记录写入业务日志，主流程运行期间禁用设置菜单，清理结束后再由 UI 线程恢复。
    /// </summary>
    /// <remarks>窗口及其控件由 UI 线程管理；主流程使用独立线程，关闭时请求停止并解除本次新增的事件订阅。</remarks>
    public partial class MainWindow : System.Windows.Window
    {
        MainWindowModel model;
        bool stop = true;
        Thread mainThread = null;
        /// <summary>独立于检测启停的图片清理服务；窗口加载时创建，关闭时请求停止并释放计时器。</summary>
        private ImageCleanupService imageCleanupService;
        /// <summary>主界面右侧融合截面的低优先级刷新计时器，由 UI 线程在窗口加载、关闭时启停。</summary>
        private DispatcherTimer fusionDisplayTimer;
        /// <summary>界面已绘制的自动截面，用引用识别有无新结果，每轮开始时清空。</summary>
        private FusionDisplayFrame displayedFusionFrame;
        /// <summary>用户已在本轮选帧回看时暂停自动截面刷新，只在 UI 线程访问。</summary>
        private bool inspectionReviewPinned;

        //JAKARobot robot = new JAKARobot();


        //readonly UserHWindowControl hWindow数模图 = new UserHWindowControl();
        //readonly UserHWindowControl hWindowControl = new UserHWindowControl();
        //readonly Wpf_halcon.ImageControl2 hWindowModel = new Wpf_halcon.ImageControl2();
        //readonly Wpf_halcon.ImageControl2 hWindowControl = new Wpf_halcon.ImageControl2();

        /// <summary>
        /// 初始化主窗口和数据模型，从程序集读取标题版本，按现有配置创建机器人与 PLC 实例并绑定运行完成通知。
        /// 选择 PI 通讯时订阅收发日志；保留各机器人现有的连接方式初始化和语言选择。
        /// </summary>
        /// <remarks>必须在 UI 线程创建；通讯和运行通知订阅在 Window_Closing 中解除，设备的运行及清理由主流程负责。</remarks>
        public MainWindow()
        {
            if (!HslCommunication.Authorization.SetAuthorizationCode("0293fde5-6e7c-4c76-bacd-e3bdb0ee6187"))
            {
                System.Windows.Forms.MessageBox.Show("active failed");
            }

            InitializeComponent();
            Lable_Title.ContentStringFormat = $"   {{0}} {typeof(MainWindow).Assembly.GetName().Version} ";
            model = new MainWindowModel();
            this.DataContext = model.mainModel;
            model.RunFinished += OnRunFinished;


            //打开通讯

            //model.InitCommunicationConnection();
            switch (model.robotType)
            {
                case RobotType.YRCRobot:
                    //model.robot = new YRCRobot();
                    break;
                case RobotType.JAKARobot:
                    model.robot = new JAKARobot();
                    break;
                case RobotType.FanucRobot:
                    model.robot = new FanucRobot();
                    break;
                case RobotType.KukaRobot:
                    model.robot = new KukaRobot();
                    ((KukaRobot)model.robot).robotConnectType = model.robotConnectType;
                    ((KukaRobot) model.robot).InitCommunicationConnection();
                    break;
                case RobotType.KawasakiRobot:
                    model.robot = new KawasakiRobot();
                    ((KawasakiRobot)model.robot).robotConnectType = model.robotConnectType;

                    ((KawasakiRobot)model.robot).InitCommunicationConnection();

                    break;
            }

            switch (model.plcType)
            {
                case PlcType.MelsecPlc:
                    model.plc = new MelsecPlc();
                    break;
                case PlcType.OmronPlc:
                    model.plc = new OmronPlc();
                    break;
                case PlcType.ToyotaPlc:
                    model.plc = new ToyotaPlc();
                    break;
                case PlcType.PISerialPort:
                    model.plc = new PISerialPort();
                    ((PISerialPort)model.plc).DataReceived += OnDataReceived;
                    ((PISerialPort)model.plc).DataSent += OnDataSent;
                    break;
            }

            //语言选择确定
            if (GlobalVarAndFunc.LANGUAGE_ID == "zh-CN")
            {
                MenuItem_chineseLanguage.IsChecked = true;
            }
            else
            {
                MenuItem_englishLanguage.IsChecked = true;
            }
        }
        /// <summary>
        /// 主窗口加载后绑定图像、点云及相机数量通知，启动融合截面刷新和每日图片清理，再通过启停入口启动主流程。
        /// 自动启动复用按钮入口的仿真路径检查、线程检查和菜单状态控制，与 PI 调试版本保持一致。
        /// </summary>
        /// <param name="sender">触发 Loaded 事件的主窗口，本方法不读取该参数。</param>
        /// <param name="e">WPF 加载事件参数，本方法不读取其内容。</param>
        /// <remarks>仅在 UI 线程执行，绑定轨迹点选及结果显示事件；自动启动会创建主流程线程并连接设备，退出清理由主流程负责。</remarks>
        private void Window_Loaded(object sender, RoutedEventArgs e)
        {

            //GlobalVarAndFunc.ReadLanguageID();
            //GlobalVarAndFunc.LanguageDicInit();
            //GeneralFunc.ChangeLanguateFun(typeof(FormVision), this);


            model.DispImageHWindowNumericalModelDiagramEvent += hWindowModel.SetImageSource;
            model.DispPolylineHWindowNumericalModelDiagramEvent += hWindowModel.AddPolyline;
            hWindowModel.PreviewMouseLeftButtonUp += InspectionTrajectory_MouseLeftButtonUp;

            model.DispClearHWindowControlEvent += ClearInspectionDisplay;
            model.DispImageWithoutCloneHWindowControlEvent += hWindowControl.SetImageSource;
            model.DispTextInImageHWindowControlEvent += hWindowControl.AddTextBlock;
            model.DispTextInWindowHWindowControlEvent += hWindowControl.AddTextBlock;
            model.DispPolylinejHWindowControlEvent += hWindowControl.AddPolyline;
            model.DispPolygonjHWindowControlEvent += hWindowControl.AddPolygon;

            model.Disp3DPointControlEvent += _3DShowControl.AddPointCloud;
            model.Clear3DPointControlEvent += _3DShowControl.ClearPointCloud;

            model.RefreshPointsEvent += _3DShowControl.RefreshPoints;
            model.RefreshOFFEvent += _3DShowControl.RefreshOFF;
            model.RefreshOnEvent += _3DShowControl.RefreshOn;

            // 两个图片页签使用相同的相机列数量。
            model.CamCountChanged += (count) =>
            {
                Dispatcher.Invoke(() => AdjustImageResultColumns(count));
            };

            imageCleanupService = new ImageCleanupService(GetImageCleanupConfigFiles, WriteImageCleanupLog,
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "ImageCleanupState.xml"));

            fusionDisplayTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(150)
            };
            fusionDisplayTimer.Tick += OnFusionDisplayTick;
            fusionDisplayTimer.Start();

            // 显示订阅完成后复用现有启动入口，保持参数校验和运行状态控制一致。
            ButtonRun_Click(null, null);
        }

        /// <summary>从独立加载的产品列表生成图片存储配置路径快照，供后台服务读取已保存的清理时间和保存目录。</summary>
        /// <returns>当前所有产品的 OtherSet.xml 绝对路径数组；没有产品时为空数组。</returns>
        /// <exception cref="IOException">产品列表及其既有备份均无法加载。</exception>
        /// <remarks>由清理线程调用，不访问 UI 或主流程中的可变产品集合，不加载图像和检测参数。</remarks>
        private IEnumerable<string> GetImageCleanupConfigFiles()
        {
            var products = new CarNameIdSet();
            if (!products.Load())
                throw new IOException("无法加载自动清理所需的产品列表：" + products.ErrMsg);
            return products.Cars.Values.Select(product => System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "Data", "Project", product.Name, "OtherSet.xml")).ToArray();
        }

        /// <summary>将后台清理结果直接写入现有运行日志，避免清理线程同步等待界面更新。</summary>
        /// <param name="message">清理过程、磁盘比例、删除目录或异常信息。</param>
        /// <param name="warning">true 写入警告及错误日志，false 写入普通运行日志。</param>
        /// <remarks>在后台线程调用，文件写入由模型既有日志锁串行化；写入异常由服务日志边界记录。</remarks>
        private void WriteImageCleanupLog(string message, bool warning)
        {
            model.WriteLog("[图片自动清理] " + message, warning ? LogType.warn : LogType.normal, DateTime.Now);
        }

        /// <summary>将 PI 接收数据转换为十六进制日志，添加当前 VIN 和调用信息后，按原始收发时间写入日志文件。</summary>
        /// <param name="sender">产生事件的 PI 通讯实例，本方法不读取该参数。</param>
        /// <param name="e">非空接收事件参数，包含本次原始字节快照及接收时间。</param>
        /// <remarks>在串口接收线程同步执行，不访问 UI；日志异常由 PI 的事件通知边界记录到调试输出。</remarks>
        private void OnDataReceived(object sender, PISerialPortDataEventArgs e)
        {
            string message = model.ProcessMessage("[PI 输入/RX] " + BitConverter.ToString(e.Data).Replace('-', ' '), LogType.normal);
            model.WriteLog(message, LogType.normal, e.Timestamp);
        }

        /// <summary>将 PI 已发送数据转换为十六进制日志，添加当前 VIN 和调用信息后，按实际发送时间写入日志文件。</summary>
        /// <param name="sender">产生事件的 PI 通讯实例，本方法不读取该参数。</param>
        /// <param name="e">非空发送事件参数，包含本次完整报文快照及发送时间。</param>
        /// <remarks>在实际发送线程同步执行，不访问 UI；日志异常由 PI 的事件通知边界记录到调试输出。</remarks>
        private void OnDataSent(object sender, PISerialPortDataEventArgs e)
        {
            string message = model.ProcessMessage("[PI 输出/TX] " + BitConverter.ToString(e.Data).Replace('-', ' '), LogType.normal);
            model.WriteLog(message, LogType.normal, e.Timestamp);
        }

        /// <summary>窗口关闭时停止截面刷新并请求主流程及图片清理停止，解除运行完成和 PI 收发日志订阅。</summary>
        /// <param name="sender">正在关闭的主窗口，本方法不读取该参数。</param>
        /// <param name="e">WPF 关闭事件参数，本方法不更改取消状态。</param>
        /// <remarks>仅在 UI 线程调用；此处不等待主线程退出，通讯和相机仍由主流程的 finally 负责关闭。</remarks>
        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (fusionDisplayTimer != null)
            {
                fusionDisplayTimer.Stop();
                fusionDisplayTimer.Tick -= OnFusionDisplayTick;
            }
            model.stop = true;
            imageCleanupService?.Dispose();
            model.RunFinished -= OnRunFinished;
            if (model.plc is PISerialPort piSerialPort)
            {
                piSerialPort.DataReceived -= OnDataReceived;
                piSerialPort.DataSent -= OnDataSent;
            }
            //model.StopCommunicationThread();

        }

        /// <summary>按当前产品的相机数量调整图片列表和 NG 列表的列可见性，显示列等宽分配空间。</summary>
        /// <param name="camCount">当前相机配置数量；显示数量沿用原列表规则，限制在 1 至预定义列数之间。</param>
        /// <remarks>由界面线程调用。表格未完成初始化时跳过该表格。</remarks>
        private void AdjustImageResultColumns(int camCount)
        {
            try
            {
                foreach (var grid in new[] { _2DResultDataGrid, ngResultDataGrid })
                {
                    if (grid == null)
                        continue;

                    int visibleCount = Math.Max(1, Math.Min(camCount, grid.Columns.Count));
                    for (int i = 0; i < grid.Columns.Count; i++)
                    {
                        var column = grid.Columns[i];
                        column.Visibility = i < visibleCount ? Visibility.Visible : Visibility.Collapsed;
                        if (i < visibleCount)
                            column.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"调整图片列表相机列失败：{ex}");
            }
        }

        private void min_Btn_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }


        private void btnMin_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }

        private void btnMax_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = this.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void btnClose_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPasswordLogin(out WindowPassWord.PasswordUserType userType))
            {
                return;
            }

            if (userType == WindowPassWord.PasswordUserType.Administrator
                 || userType == WindowPassWord.PasswordUserType.SuperAdministrator)
            {
                model.ShowMessage($"{userType} 关闭软件");
               this.Close();
            }
           
        }

        private void TopMain_MouseLeftBtnDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
                this.DragMove();
        }

        /// <summary>统一设置标准块、通讯、相机和产品设置菜单的可用状态，使运行过程和清理过程共用同一组限制。</summary>
        /// <param name="enabled">true 表示允许进入设置，false 表示禁用这些入口。</param>
        /// <remarks>必须在 UI 线程调用，只更新菜单控件。</remarks>
        private void SetMenusEnabled(bool enabled)
        {
            MenuItem_standardBlockTest.IsEnabled = enabled;
            MenuItem_signalSetting.IsEnabled = enabled;
            MenuItem_camSetting.IsEnabled = enabled;
            MenuItem_productSetting.IsEnabled = enabled;
        }

        /// <summary>接收主流程清理完成通知，将菜单恢复安排到 UI 线程，并校验通知仍属于当前运行线程。</summary>
        /// <remarks>由结束中的主流程线程同步调用；窗口已进入关闭时忽略，通过线程身份避免旧通知影响随后启动的新流程。</remarks>
        private void OnRunFinished()
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                return;

            Thread finishedThread = Thread.CurrentThread;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // 只恢复本次运行的菜单，避免旧通知影响已经启动的新流程。
                if (mainThread == finishedThread)
                    SetMenusEnabled(true);
            }));
        }

        /// <summary>
        /// 按启停按钮状态启动主流程或请求停止；启动前检查仿真目录和已有线程，先禁用设置菜单再启动工作线程。
        /// 停止只设置退出请求，等待主流程清理完成通知恢复菜单，避免关闭设备时进入调试界面。
        /// </summary>
        /// <param name="sender">触发启停的按钮；本方法不读取该参数。</param>
        /// <param name="e">WPF 点击事件参数；本方法不读取该参数。</param>
        /// <remarks>仅在 UI 线程调用；创建主流程线程并修改运行按钮及模型停止状态，不同步等待主流程结束。</remarks>
        private void ButtonRun_Click(object sender, RoutedEventArgs e)
        {
            //正常启动
            if ((string)ButtonRun.Content == _3DLaserGlueInspection.Resources.LanguageDict.Start)
            {
                if (model.simulation)
                {
                    if (model.simulationPath == "")
                    {
                        model.ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.SimulationPathNotFilledIn, LogType.warn);
                        return;
                    }
                    else if (!Directory.Exists(model.simulationPath))
                    {
                        model.ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.SimulationPathDoesNotExist, LogType.warn);
                        return;
                    }
                }
                if (mainThread != null && mainThread.IsAlive)
                {
                    model.ShowMessage(_3DLaserGlueInspection.Resources.LanguageDict.TheMainThreadIsAlreadyRunning, LogType.warn);
                    return;
                }

                model.stop = false;
                mainThread = new Thread(model.MainRun);

                model.mainModel.buttonRunContentControl = _3DLaserGlueInspection.Resources.LanguageDict.Stop;
                model.mainModel.buttonRunTagControl = "\uE67A";

                // 在线程启动前禁用菜单，避免 MainRun 快速退出后再次被禁用。
                SetMenusEnabled(false);
                mainThread.Start();
            }
            else
            {
                model.stop = true;
                model.mainModel.buttonRunContentControl = _3DLaserGlueInspection.Resources.LanguageDict.Start;
                model.mainModel.buttonRunTagControl = "\uE658";

                // 菜单由 RunFinished 通知在主流程清理结束后恢复。
            }

            ////测试
            ////PieChartResult.Series[0].Values = new ChartValues<double> { 100 };
            //model.mainModel.OKCountControl += 2;
            //model.mainModel.NGCountControl += 1;

        }
        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (simulationCheck.Visibility == Visibility.Visible)
                {
                    simulationCheck.Visibility = Visibility.Hidden;
                    simulationPath.Visibility = Visibility.Hidden;
                    DemoCheck.Visibility = Visibility.Hidden;
                }
                else
                {
                    simulationCheck.Visibility = Visibility.Visible;
                    simulationPath.Visibility = Visibility.Visible;
                    DemoCheck.Visibility = Visibility.Visible;

                }
            }
        }

        private void simulationPath_TextChanged(object sender, TextChangedEventArgs e)
        {
            model.simulationPath = simulationPath.Text;
        }

        private void simulationCheck_Click(object sender, RoutedEventArgs e)
        {
            model.simulation = (bool)simulationCheck.IsChecked;
        }

        private bool TryPasswordLogin(out WindowPassWord.PasswordUserType userType)
        {
            WindowPassWord formPassword = new WindowPassWord();
            bool loginSucceeded = formPassword.ShowDialog() == true;
            userType = formPassword.LoginUserType;
            return loginSucceeded && userType != WindowPassWord.PasswordUserType.None;
        }

        private void ShowAdministratorPermissionDenied()
        {
            System.Windows.Forms.MessageBox.Show(
                _3DLaserGlueInspection.Resources.LanguageDict.AdministratorCannotEnterPage,
                _3DLaserGlueInspection.Resources.LanguageDict.Prompt,
                System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Warning);
        }
        private void MenuItem_camSetting_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPasswordLogin(out WindowPassWord.PasswordUserType userType))
            {
                return;
            }

            if (userType == WindowPassWord.PasswordUserType.SuperAdministrator)
            {
                WindowCamera windowCamera = new WindowCamera();
                windowCamera.ShowDialog();
            }
            else
            {
                ShowAdministratorPermissionDenied();
            }
        }

        private void MenuItem_databaseQuery_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPasswordLogin(out WindowPassWord.PasswordUserType userType))
            {
                return;
            }

            if (userType != WindowPassWord.PasswordUserType.Administrator
                && userType != WindowPassWord.PasswordUserType.SuperAdministrator)
            {
                ShowAdministratorPermissionDenied();
                return;
            }

            string sqlExecutablePath = System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "sqlForm",
                "sql.exe");

            if (!File.Exists(sqlExecutablePath))
            {
                System.Windows.MessageBox.Show(
                    sqlExecutablePath,
                    _3DLaserGlueInspection.Resources.LanguageDict.Prompt,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = sqlExecutablePath,
                    WorkingDirectory = System.IO.Path.GetDirectoryName(sqlExecutablePath),
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    ex.Message,
                    _3DLaserGlueInspection.Resources.LanguageDict.Prompt,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void MenuItem_PLCSetting_signalSetting_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPasswordLogin(out WindowPassWord.PasswordUserType userType))
            {
                return;
            }

            if (userType == WindowPassWord.PasswordUserType.SuperAdministrator)
            {
                model.plc.ShowForm();
            }
            else
            {
                ShowAdministratorPermissionDenied();
            }
        }


        private void MenuItem_robotSetting_signalSetting_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPasswordLogin(out WindowPassWord.PasswordUserType userType))
            {
                return;
            }

            if (userType == WindowPassWord.PasswordUserType.SuperAdministrator)
            {
                model.robot.ShowForm();
            }
            else
            {
                ShowAdministratorPermissionDenied();
            }
        }

        private void MenuItem_productSetting_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPasswordLogin(out WindowPassWord.PasswordUserType userType))
            {
                return;
            }

            if (userType == WindowPassWord.PasswordUserType.SuperAdministrator)
            {
                new CarNameIdSet().ShowCarSetForm(CamParams.GetParamNames());
            }
            else
            {
                ShowAdministratorPermissionDenied();
            }
        }

        private void MenuItem_paraSetting_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPasswordLogin(out WindowPassWord.PasswordUserType userType))
            {
                return;
            }

            if (userType == WindowPassWord.PasswordUserType.SuperAdministrator)
            {
                new WindowVision().ShowDialog();
            }
            else
            {
                ShowAdministratorPermissionDenied();
            }
        }

        private void MenuItem_standardBlockTest_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPasswordLogin(out WindowPassWord.PasswordUserType userType))
            {
                return;
            }

            if (userType == WindowPassWord.PasswordUserType.SuperAdministrator)
            {
                WindowStandardBlockTest window = new WindowStandardBlockTest();
                window.Owner = this;
                window.ShowDialog();
            }
            else
            {
                ShowAdministratorPermissionDenied();
            }
        }

        private void MenuItem_changePasswordSetting_Click(object sender, RoutedEventArgs e)
        {
            new WindowNewPassWord().ShowDialog();
        }


        private void Show2DWindow()
        {
            hWindowControl.Visibility = Visibility.Visible;
            _3DShowControl.Visibility = Visibility.Hidden;

        }
        private void Show3DWindow()
        {
            hWindowControl.Visibility = Visibility.Hidden;
            _3DShowControl.Visibility = Visibility.Visible;

        }

        /// <summary>按结果页签切换三维产品结果、二维图片列表及 NG 选中帧。</summary>
        /// <param name="sender">主窗口结果页签控件。</param>
        /// <param name="e">选择变更事件，使用事件源过滤内部表格传来的选择变更。</param>
        /// <remarks>仅在界面线程处理；控件初始化时页签引用可能尚未就绪。</remarks>
        private void TabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, resultTabControl))
                return;

            if (productResultTab?.IsSelected == true)
                Show3DWindow();
            else if (pictureListTab?.IsSelected == true)
                Show2DWindow();
            else if (ngResultTab?.IsSelected == true)
                ShowSelectedNgImage();
        }

        /// <summary>清除上一轮右侧结果及手动选帧状态，让下一轮的首个有效截面可以自动显示。</summary>
        /// <remarks>检测主线程通过 Dispatcher 同步调用，本方法在 UI 线程操作显示控件和自动刷新状态。</remarks>
        private void ClearInspectionDisplay()
        {
            displayedFusionFrame = null;
            inspectionReviewPinned = false;
            hWindowControl.Clear();
        }

        /// <summary>按计时器间隔绘制最新已完成的融合截面，并复用原有的胶宽、胶高和基准线绘图。</summary>
        /// <param name="sender">界面刷新计时器，本方法不读取其实例。</param>
        /// <param name="e">计时器事件参数，本方法不读取其内容。</param>
        /// <remarks>仅在 UI 线程运行；用户查看历史帧或三维画面时暂停。只读取本轮结果持有的矩阵，绘制完成后无需释放。</remarks>
        private void OnFusionDisplayTick(object sender, EventArgs e)
        {
            if (inspectionReviewPinned || !hWindowControl.IsVisible || showing)
                return;

            var frame = model.LatestFusionDisplayFrame;
            if (frame == null || ReferenceEquals(displayedFusionFrame, frame))
                return;

            var offset = LaserSectionFusion.GetSectionDisplayOffset(frame.Cut, true);
            GlobalVarAndFunc.ShowImageData(frame.Cut.ShowWidth, frame.Cut.ShowHeight, frame.Cut, frame.Result.PlotSettings,
                frame.Contour, frame.Region, frame.Rectangle, frame.Result.Data, frame.Result.Verdict,
                ref hWindowControl, ref showing, ref olockShow, offset.X, offset.Y);
            displayedFusionFrame = frame;
        }

        /// <summary>
        /// 从已显示的二维检测结果中选取离点击最近的帧，切换到图片列表并滚动到对应单元格。
        /// 同一帧有多台相机时优先沿用当前相机列，其次选择第一个有图片的可见列。
        /// 融合段使用 Cam1 轨迹索引定位实际提交判定的主相机单元格。
        /// </summary>
        /// <param name="sender">主界面二维轨迹控件，不读取其实例。</param>
        /// <param name="e">左键释放事件；成功选中单元格时标记为已处理。</param>
        /// <remarks>仅在 UI 线程执行，通过原有单元格选择事件刷新检测结果和黄色圆点。</remarks>
        private void InspectionTrajectory_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!hWindowModel.TryPickTrajectoryPoint(e, model.TrajectoryFrames, out var frame))
                return;

            string frameNumber = $"{frame.SegmentIndex}:{frame.ImageIndex}";
            System.Windows.Controls.DataGrid currentGrid = ngResultTab.IsSelected ? ngResultDataGrid : _2DResultDataGrid;
            int preferredCamera = currentGrid.Columns.IndexOf(currentGrid.CurrentColumn);
            bool fusion = model.TryGetFusionReviewFrame(0, frame.SegmentIndex, frame.ImageIndex, out var review);
            if (fusion)
            {
                preferredCamera = review.Camera;
                frameNumber = $"{frame.SegmentIndex}:{review.Image}";
            }
            var cell = new DataGridCellInfo();
            foreach (ImageResultRecord row in _2DResultDataGrid.Items)
            {
                for (int cameraIndex = 0; cameraIndex < _2DResultDataGrid.Columns.Count; cameraIndex++)
                {
                    var column = _2DResultDataGrid.Columns[cameraIndex];
                    if ((fusion && cameraIndex != preferredCamera) || column.Visibility != Visibility.Visible
                        || GetImageListFrameNumber(row, cameraIndex) != frameNumber)
                        continue;
                    if (!cell.IsValid || cameraIndex == preferredCamera)
                        cell = new DataGridCellInfo(row, column);
                }
                if (cell.IsValid && _2DResultDataGrid.Columns.IndexOf(cell.Column) == preferredCamera)
                    break;
            }
            if (!cell.IsValid)
                return;

            pictureListTab.IsSelected = true;
            _2DResultDataGrid.ScrollIntoView(cell.Item, cell.Column);
            _2DResultDataGrid.SelectedCells.Clear();
            _2DResultDataGrid.CurrentCell = cell;
            if (!_2DResultDataGrid.SelectedCells.Contains(cell))
                _2DResultDataGrid.SelectedCells.Add(cell);
            e.Handled = true;
        }

        /// <summary>读取图片列表在指定相机列的段内帧号，统一图上点选和表格点选的列解释。</summary>
        /// <param name="row">图片列表的一行，包含各相机的图片编号。</param>
        /// <param name="cameraIndex">按列定义顺序的相机索引，0 至 3 分别对应 Cam1 至 Cam4。</param>
        /// <returns>已有图片的编号格式为“段索引:帧索引”；空单元格或未知相机返回空值。</returns>
        private static string GetImageListFrameNumber(ImageResultRecord row, int cameraIndex)
        {
            switch (cameraIndex)
            {
                case 0: return row.Cam1;
                case 1: return row.Cam2;
                case 2: return row.Cam3;
                case 3: return row.Cam4;
                default: return null;
            }
        }

        /// <summary>从原图片列表选中的单元格解析相机、检测段和段内帧号，显示该帧并暂停本轮自动刷新。</summary>
        /// <param name="sender">原图片结果表格。</param>
        /// <param name="e">单元格选择变更事件；空位置没有可回看的帧。</param>
        /// <remarks>仅在界面线程调用。</remarks>
        private void _2DResultDataGrid_SelectedCellsChanged(object sender, SelectedCellsChangedEventArgs e)
        {
            Show2DWindow();
            if (e.AddedCells.Count == 0 || !(e.AddedCells[0].Item is ImageResultRecord row))
                return;

            int cameraIndex = _2DResultDataGrid.Columns.IndexOf(e.AddedCells[0].Column);
            string frameNumber = GetImageListFrameNumber(row, cameraIndex);

            var indices = frameNumber?.Split(':');
            if (indices?.Length == 2 && int.TryParse(indices[0], out int segmentIndex)
                && int.TryParse(indices[1], out int imageIndex))
            {
                inspectionReviewPinned = true;
                ShowInspectionFrame(cameraIndex, segmentIndex, imageIndex);
            }
        }

        /// <summary>当 NG 列表选中单元格变化时，尝试查看该相机单元格的二维检测结果。</summary>
        /// <param name="sender">NG 检测图片表格。</param>
        /// <param name="e">单元格选择变更事件；移除选择时无需更新结果视图。</param>
        /// <remarks>仅在界面线程调用。</remarks>
        private void NgResultDataGrid_SelectedCellsChanged(object sender, SelectedCellsChangedEventArgs e)
        {
            if (e.AddedCells.Count > 0)
                ShowSelectedNgImage();
        }

        /// <summary>从 NG 列表当前选中的相机列和行定位二维检测帧并暂停本轮自动刷新，空白格不触发结果切换。</summary>
        /// <remarks>由界面线程在选中单元格或切回 NG 页签时调用，按照列的定义顺序识别相机。</remarks>
        private void ShowSelectedNgImage()
        {
            if (ngResultDataGrid == null || ngResultDataGrid.SelectedCells.Count == 0)
                return;

            var cell = ngResultDataGrid.SelectedCells[0];
            int cameraIndex = ngResultDataGrid.Columns.IndexOf(cell.Column);
            if (!(cell.Item is NgImageResultRow row) || !(row.GetFrame(cameraIndex) is NgImageResultRecord frame))
                return;

            inspectionReviewPinned = true;
            Show2DWindow();
            ShowInspectionFrame(cameraIndex, frame.SegmentIndex, frame.ImageIndex, frame.ImageKey);
        }

        /// <summary>定位本轮检测帧并绘制二维结果和检测位置；融合模式的单路和双路结果按保存的截面坐标绘制。</summary>
        /// <param name="cameraIndex">相机索引，范围为 0 到 3，分别对应 Cam1 到 Cam4。</param>
        /// <param name="segmentIndex">当前产品从零开始的检测段索引。</param>
        /// <param name="imageIndex">该检测段从零开始的采集帧索引。</param>
        /// <param name="ngImageKey">从 NG 列表回看时提供的采集时间键，用于核对帧及显示无轮廓的判定；普通列表传空。</param>
        /// <remarks>仅在 UI 线程读取模型持有的结果，不释放轮廓及区域矩阵。绘制失败时提示异常详情。</remarks>
        private void ShowInspectionFrame(int cameraIndex, int segmentIndex, int imageIndex, long? ngImageKey = null)
        {
            try
            {
                if (model == null) return;
                if (!ngImageKey.HasValue && model.TryGetFusionReviewFrame(cameraIndex, segmentIndex, imageIndex, out var review))
                {
                    cameraIndex = review.Camera;
                    imageIndex = review.Image;
                }
                string cameraKey = $"Cam{cameraIndex + 1}";
                if (!model.ImageKeys.TryGetValue(cameraKey, out var segments)
                    || segmentIndex < 0 || segmentIndex >= segments.Count)
                    return;

                var frames = segments[segmentIndex];
                if (imageIndex < 0 || imageIndex >= frames.Count)
                    return;

                long imageKey = frames[imageIndex];
                if (ngImageKey.HasValue && ngImageKey.Value != imageKey)
                    return;

                // 轨迹点先于轮廓回放独立更新，缺少轮廓的帧也能正确移动黄点。
                hWindowModel.RemoveChildren(model.showCheckPoint);
                model.showCheckPoint = null;
                var segmentPoints = model.glue2DCheckPoint[cameraKey][segmentIndex];
                bool hasPoint;
                System.Windows.Point point;
                lock (segmentPoints)
                    hasPoint = segmentPoints.TryGetValue(imageKey, out point);
                if (hasPoint)
                    model.showCheckPoint = hWindowModel.AddCircle(point, 5, Colors.Yellow);

                model.outLineDict[cameraKey][segmentIndex].TryGetValue(imageKey, out Mat contour);
                if (contour == null && !ngImageKey.HasValue)
                {
                    hWindowControl.SetImageSource(null);
                    return;
                }

                var cutSet = model.sets[model.car.Name].CutSets[segmentIndex];
                var imageSets = cutSet.imageSet[cameraIndex];
                int parameterId = model.GetRuntimeParameterId(cameraKey, segmentIndex, imageIndex,
                    Math.Min(cutSet.ImageNum, imageSets.Count));
                var plot = model.GetResultPlotSettings(cameraKey, segmentIndex, imageKey, parameterId >= 0 ? imageSets[parameterId] : null);
                var offset = LaserSectionFusion.GetSectionDisplayOffset(cutSet, plot.Projected);

                var size = model.displaySize[cameraKey][segmentIndex];
                int width = (int)size.Width;
                int height = (int)size.Height;
                model.glueRegionDict[cameraKey][segmentIndex].TryGetValue(imageKey, out Mat region);
                model.glueSmallRectRegionDict[cameraKey][segmentIndex].TryGetValue(imageKey, out Mat rectangle);
                if (parameterId >= 0
                    && model.glueDataDict[cameraKey][segmentIndex].TryGetValue(imageKey, out Data data)
                    && (ngImageKey.HasValue || region != null || data.baseLineFit?.IsValid == true)
                    && model.glueResultDict[cameraKey][segmentIndex].TryGetValue(imageKey, out BResult result))
                {
                    GlobalVarAndFunc.ShowImageData(width, height, cutSet,
                        plot.Settings, contour, region, rectangle, data, result, ref hWindowControl, ref showing, ref olockShow, offset.X, offset.Y);
                }
                else if (contour != null)
                {
                    GlobalVarAndFunc.ShowImageData(width, height, cutSet, contour,
                        ref hWindowControl, ref showing, ref olockShow, offset.X, offset.Y);
                }
                else
                {
                    hWindowControl.SetImageSource(null);
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(ex.ToString());
            }
        }


        bool showing;
        object olockShow = new object();

        private void MenuItem_chineseLanguage_Click(object sender, RoutedEventArgs e)
        {
            MenuItem_chineseLanguage.IsChecked = true;
            MenuItem_englishLanguage.IsChecked = false;

            GlobalVarAndFunc.SwitchLanguage("zh-CN");
        }

        private void MenuItem_englishLanguage_Click(object sender, RoutedEventArgs e)
        {
            MenuItem_chineseLanguage.IsChecked = false;
            MenuItem_englishLanguage.IsChecked = true;

            GlobalVarAndFunc.SwitchLanguage("en-US");
        }

        private void menuItem_custom_Click(object sender, RoutedEventArgs e)
        {

        }

        private void DemoCheck_Checked(object sender, RoutedEventArgs e)
        {
            model.isDemoMode = (bool)DemoCheck.IsChecked;
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            double transformRX =0, transformRY = 0, transformRZ = 0;
            CoordinateTransform.transformCartPose2(
                    -179.779, 178.588, -3.603,
                    2,
                    ref transformRX,
                    ref transformRY,
                    ref transformRZ,
                    0);
        }

        private void handVinCheck_Click(object sender, RoutedEventArgs e)
        {
            model.isHandVIN = (bool)handVinCheck.IsChecked;
            if (model.isHandVIN)
            {
                handVIN.IsEnabled = true;
            }
            else
            {
                handVIN.IsEnabled = false;
            }
        }

        private void handVIN_TextChanged(object sender, TextChangedEventArgs e)
        {
            model.handVIN = handVIN.Text;
        }

        //void ShowImageData(int showWidth, int showHeight, Mat hXLDCont10mm)
        //{
        //    if (!showing)
        //    {
        //        showing = true;
        //        try
        //        {
        //            lock (olockShow)
        //            {
        //                Mat mat = new Mat();
        //                mat = Mat.Zeros((int)(showHeight * Vision.scaleSize), (int)(showWidth * Vision.scaleSize), MatType.CV_8UC3);
        //                hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(mat));
        //                //DispImageWithoutCloneHWindowControlEvent(GlobalVarAndFunc.ConvertMatToBitmapImage(mat));//扩画布
        //                PointCollection points = new PointCollection();
        //                for (int i = 0; i < hXLDCont10mm.Rows; i++)
        //                {
        //                    System.Windows.Point point = new System.Windows.Point();
        //                    point.X = hXLDCont10mm.At<double>(i, 0);
        //                    point.Y = hXLDCont10mm.At<double>(i, 1);
        //                    points.Add(point);
        //                }
        //                //DispPolylinejHWindowControlEvent(points, Colors.Gray);
        //                hWindowModel.AddPolyline(points, Colors.Gray);
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Windows.Forms.MessageBox.Show(ex.ToString());
        //        }
        //        showing = false;
        //    }
        //}
        //void ShowImageData(int showWidth, int showHeight, Mat hXLDCont10mm, Mat hRegion, Mat hRegionSmallestRectangle2, Data data, bResult bResult)
        //{
        //    if (!showing)
        //    {
        //        showing = true;
        //        try
        //        {
        //            lock (olockShow)
        //            {
        //                Mat mat = new Mat();
        //                mat = Mat.Zeros((int)(showHeight * Vision.scaleSize), (int)(showWidth * Vision.scaleSize), MatType.CV_8UC3);

        //                //DispImageWithoutCloneHWindowControlEvent(GlobalVarAndFunc.ConvertMatToBitmapImage(mat));//扩画布
        //                hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(mat));

        //                PointCollection points = new PointCollection();
        //                for (int i = 0; i < hXLDCont10mm.Rows; i++)
        //                {
        //                    System.Windows.Point point = new System.Windows.Point();
        //                    point.X = hXLDCont10mm.At<double>(i, 0);
        //                    point.Y = hXLDCont10mm.At<double>(i, 1);
        //                    points.Add(point);
        //                }
        //                //DispPolylinejHWindowControlEvent(points, Colors.Gray);
        //                hWindowModel.AddPolyline(points, Colors.Gray);

        //                if (!hRegion.Empty())
        //                {
        //                    PointCollection regionPoints = new PointCollection();
        //                    for (int i = 0; i < hRegion.Rows; i++)
        //                    {
        //                        System.Windows.Point point = new System.Windows.Point();
        //                        point.X = hRegion.At<double>(i, 0);
        //                        point.Y = hRegion.At<double>(i, 1);
        //                        regionPoints.Add(point);
        //                    }

        //                    hWindowModel.AddPolygon(points, Colors.Red, "fill");

        //                    //DispPolygonjHWindowControlEvent(regionPoints, Colors.Red, "fill");
        //                    PointCollection regionSmallestRectangle2Points = new PointCollection();
        //                    for (int i = 0; i < hRegionSmallestRectangle2.Rows; i++)
        //                    {
        //                        System.Windows.Point point = new System.Windows.Point();
        //                        point.X = hRegionSmallestRectangle2.At<double>(i, 0);
        //                        point.Y = hRegionSmallestRectangle2.At<double>(i, 1);
        //                        regionSmallestRectangle2Points.Add(point);
        //                    }

        //                    //DispPolygonjHWindowControlEvent(regionSmallestRectangle2Points, Colors.Blue, "margin");
        //                    hWindowModel.AddPolygon(regionSmallestRectangle2Points, Colors.Blue, "margin");

        //                    string text = _3DLaserGlueInspection.Resources.LanguageDict.GlueHeight+":" + $"{data.胶高:0.00}\r\n"
        //                       + _3DLaserGlueInspection.Resources.LanguageDict.GlueWidth+":" + $"{data.胶宽:0.00}\r\n"
        //                       + _3DLaserGlueInspection.Resources.LanguageDict.Area+":" + $"{data.面积:0.00}";


        //                    //DispTextInImageHWindowControlEvent(text, Colors.Black, (int)data.column, (int)data.row);
        //                    hWindowModel.AddTextBlock(text, Colors.Black, (int)data.column, (int)data.row);

        //                    //hWindowControl.DispTextInImage(text, data.row, data.column);
        //                    string textWindow1 = _3DLaserGlueInspection.Resources.LanguageDict.GlueWidth+":" + (bResult.胶宽 ? "OK" : "NG");
        //                    string textWindow2 = _3DLaserGlueInspection.Resources.LanguageDict.GlueHeight+":" + (bResult.胶高 ? "OK" : "NG");
        //                    string textWindow3 = _3DLaserGlueInspection.Resources.LanguageDict.Area+":" + (bResult.面积 ? "OK" : "NG");
        //                    string textWindow = textWindow1 + "\r\n" + textWindow2 + "\r\n" + textWindow3;

        //                    //DispTextInImageHWindowControlEvent(textWindow, Colors.Black, 10, 10);
        //                    hWindowModel.AddTextBlock(textWindow, Colors.Black, 10, 10);

        //                }
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Windows.Forms.MessageBox.Show(ex.ToString());
        //        }
        //        showing = false;
        //    }
        //}


    }
}

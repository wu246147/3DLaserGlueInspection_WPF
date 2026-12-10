using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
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
using System.Windows.Shapes;
using System.Xml.Serialization;
using OpenCvSharp;
using Wpf_Replace_halcon;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.ToolTip;
using _3DLaserGlueInspection;
using System.Data.Common;
using System.Diagnostics;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.Rebar;
using System.Windows.Media.Media3D;
using System.Reflection;
using LiveCharts.Configurations;
namespace _3DLaserGlueInspection.subForm
{
    /// <summary>
    /// WindowVision.xaml 的交互逻辑
    /// </summary>
    public partial class WindowVision : System.Windows.Window
    {

        Vision vision = new Vision();
        CarNameIdSet car = new CarNameIdSet();
        CamParams Params = new CamParams();
        Setting set;
        bool isAlter = false;

        string CamParamName;
        CutSet cutSet = null;

        Mat hImage = null;
        ImageSet imageSet = null;
        string camKey = null;

        object olockShow = new object();
        bool showing = false;

        public System.Windows.Shapes.Polygon showCheckPoint = new System.Windows.Shapes.Polygon();


        Mat robotPoseMat = new Mat();
        double robotAndCamAngle = 0;
        Wpf_Replace_halcon.PoseParameters currentRobotPose = new PoseParameters();  //当前图片的机器人位姿
        Wpf_Replace_halcon.PoseParameters lastRobotPose = new PoseParameters();     //上一张图片的机器人位姿

        SynchronizedList<long> robotPoseKeys = new SynchronizedList<long>();
        // 姿态文件格式属于整次采集数据，而不是当前选中的相机。
        // true 表示文件中的姿态包含 R7，false 表示旧的六轴格式，null 表示尚未成功加载。
        bool? recordedRobotPoseHasR7 = null;
        SynchronizedList<PoseParameters> robotPoseValues = new SynchronizedList<PoseParameters>();  //机器人位姿
        SynchronizedList<Dictionary<string, SynchronizedList<long>>> ImageKeys = new SynchronizedList<Dictionary<string, SynchronizedList<long>>>();//指示拍照位置
        SynchronizedList<Dictionary<string, Dictionary<long, Mat>>> Images = new SynchronizedList<Dictionary<string, Dictionary<long, Mat>>>();//分段-相机-时间-图片

        Dictionary<string, SynchronizedList<Dictionary<long, Wpf_Replace_halcon.PoseParameters>>> CamCenter3DPoseDict = new Dictionary<string, SynchronizedList<Dictionary<long, Wpf_Replace_halcon.PoseParameters>>>();//相机位姿（眼在手上时是相对机器人坐标系，眼在手外时是相对于产品坐标系）  相机-分段-时间-机器位姿

        Dictionary<string, SynchronizedList<Dictionary<long, Wpf_Replace_halcon.PoseParameters>>> Robot3DPoseDict = new Dictionary<string, SynchronizedList<Dictionary<long, Wpf_Replace_halcon.PoseParameters>>>();//机器人位姿,但是这个是每次相机拍照时，机器人的位姿，和robotPoseValues的含义还是有区别的。
                                                                                                                                                                                                                    //
        Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>> Point3DXsDict = new Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>>();//产品点云坐标x 相机-分段-时间-点云数据
        Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>> Point3DYsDict = new Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>>();
        Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>> Point3DZsDict = new Dictionary<string, SynchronizedList<Dictionary<long, List<double>>>>();


        Mat hXLDCont10mm = new Mat();

        Data resultData = new Data();
        BResult bResult = new BResult();
        Mat outMaxRegion = new Mat();
        Mat outRegionRectangle2 = new Mat();
        Mat hXLDCont10mm3D = new Mat();


        // 2D结果映射矩阵及其调用数据
        List<double[]> pose3D = new List<double[]>();
        double[] controlRows = new double[0];
        double[] controlCols = new double[0];


        List<double[]> pointsSave = new List<double[]>();

        // 胶长检测
        int glueLenthResultStartID = -1;
        int glueLenthResultEndID = -1;
        PoseParameters glueLenthResultStartPose = new PoseParameters();
        PoseParameters glueLenthResultEndPose = new PoseParameters();
        double glueLenth = -1;

        //自动运行
        bool isAuto = false;

        // 批量矫正期间锁定参数和数据源，并阻止关闭窗口释放正在使用的图像。
        bool isCorrectingRange = false;
        ImageSet baseLineDragFrame;
        RectData[] baseLineDragRegions;
        bool isUpdatingRoiControls;

        /// <summary>显示方式下拉框中“当前位置2D”的固定索引。</summary>
        private const int TrajectoryPositionView = 5;

        /// <summary>当前检测段和相机已绘制的轨迹点，图像像素坐标与固定参数 ID 一一关联，仅在 UI 线程访问。</summary>
        private readonly List<(System.Windows.Point Position, int Item)> visionTrajectoryPoints
            = new List<(System.Windows.Point Position, int Item)>();

        /// <summary>图上点选同步切换列表期间为 true，刷新黄点时保留已经绘制的底图、轨迹和视口。</summary>
        private bool selectingTrajectoryPoint;


        /// <summary>创建视觉参数窗口，初始化原图 ROI 编辑、二维轨迹点选、参数复制菜单及控件初始状态。</summary>
        /// <remarks>必须在 WPF UI 线程创建；窗口关闭时由原有生命周期逻辑释放其持有的图像和点云。</remarks>
        public WindowVision()
        {
            InitializeComponent();
            InitializeGlueRoiControls();
            hWindowModel.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(BaseLineMouseDown), true);
            hWindowModel.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(BaseLineMouseUp), true);
            hWindowModel.PreviewMouseLeftButtonUp += VisionTrajectory_MouseLeftButtonUp;
            var resetBaseLineMenu = new System.Windows.Controls.ContextMenu();
            var resetBaseLineItem = new System.Windows.Controls.MenuItem
            {
                Header = _3DLaserGlueInspection.Resources.LanguageDict.ResetImageBaseLineRegions,
                Foreground = System.Windows.Media.Brushes.Black
            };
            resetBaseLineItem.Click += (s, e) =>
            {
                if (isCorrectingRange || imageSet == null || cutSet == null || hImage == null || hImage.IsDisposed || hImage.Empty()) return;
                EnsureImageBaseLineRegions(true);
                showBaseLineDetRegion.IsChecked = true;
                showImageComboBox.SelectedIndex = 0;
                RefreshCorrectionBaseLineRegions();
            };
            resetBaseLineMenu.Items.Add(resetBaseLineItem);
            showBaseLineDetRegion.ContextMenu = resetBaseLineMenu;

            addButton.IsEnabled = deleteButton.IsEnabled = false;
            camUsedGroupBox.IsEnabled = publicParaGridBox.IsEnabled = false;
            imageSetGrid.IsEnabled = false;
            glueLenthGrid.IsEnabled = false;

            outlineCheck.ContextMenu = new System.Windows.Controls.ContextMenu();
            outlineCheck.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyOutline);
            };

            threNumericUpDown.ContextMenu = new System.Windows.Controls.ContextMenu();
            threNumericUpDown.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyThre);
            };

            laserMinWidthNumericUpDown.ContextMenu = new System.Windows.Controls.ContextMenu();
            laserMinWidthNumericUpDown.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyThre);
            };


            singleFrameCheck.ContextMenu = new System.Windows.Controls.ContextMenu();
            singleFrameCheck.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopySingleFrame);
            };
            _3DCloudDetCheck.ContextMenu = new System.Windows.Controls.ContextMenu();
            _3DCloudDetCheck.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, Copy3DGlueDet);
            };

            toleranceRangeGrid.ContextMenu = new System.Windows.Controls.ContextMenu();
            toleranceRangeGrid.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyToleranceRange, true);
            };
            greenToleranceRangeGrid.ContextMenu = new System.Windows.Controls.ContextMenu();
            greenToleranceRangeGrid.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyGreenToleranceRange, true);
            };
            useCroppintCheck.ContextMenu = new System.Windows.Controls.ContextMenu();
            useCroppintCheck.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyUseCrop);
            };
            cropGrid.ContextMenu = new System.Windows.Controls.ContextMenu();
            cropGrid.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyCropRange);
            };
            useDiscreteDenoisingCheck.ContextMenu = new System.Windows.Controls.ContextMenu();
            useDiscreteDenoisingCheck.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyDiscreteDenoising);
            };
            discreteDenoisingGrid.ContextMenu = new System.Windows.Controls.ContextMenu();
            discreteDenoisingGrid.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyDenoisingPara);
            };

            isUseAngleOptCheck.ContextMenu = new System.Windows.Controls.ContextMenu();
            isUseAngleOptCheck.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyAngle);
            };

            correctionGrid.ContextMenu = new System.Windows.Controls.ContextMenu();
            correctionGrid.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyCorrectionScaleSize);
            };


            useBaseLineDetCheck.ContextMenu = new System.Windows.Controls.ContextMenu();
            useBaseLineDetCheck.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyUseBaseLine);
            };

            useHalfGlueWidthCheck.ContextMenu = new System.Windows.Controls.ContextMenu();
            useHalfGlueWidthCheck.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyUseHalfGlueWidth);
            };


            baseLineGrid.ContextMenu = new System.Windows.Controls.ContextMenu();
            baseLineGrid.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyBaseLine);
            };

            // 气泡检测控件沿用基准面检测的右键复制逻辑。
            useBubbleDetCheck.ContextMenu = new System.Windows.Controls.ContextMenu();
            useBubbleDetCheck.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyUseBubble);
            };

            bubbleGrid.ContextMenu = new System.Windows.Controls.ContextMenu();
            bubbleGrid.ContextMenu.Opened += (s, e) =>
            {
                CreateRightClickMenu((System.Windows.Controls.ContextMenu)s, CopyBubble);
            };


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
        //                mat = Mat.Zeros((int)(showHeight * Vision.scaleSize), (int)(showWidth  *Vision.scaleSize), MatType.CV_8UC3);

        //                //DispImageWithoutCloneHWindowControlEvent(GlobalVarAndFunc.ConvertMatToBitmapImage(mat));//扩画布
        //                hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(mat));

        //                //Console.WriteLine($"mat.Size:{mat.Size()}");

        //                //Console.WriteLine($"Polyline :");

        //                PointCollection points = new PointCollection();
        //                for (int i = 0; i < hXLDCont10mm.Rows; i++)
        //                {
        //                    System.Windows.Point point = new System.Windows.Point();
        //                    point.X = hXLDCont10mm.At<double>(i, 0);
        //                    point.Y = hXLDCont10mm.At<double>(i, 1);
        //                    points.Add(point);

        //                    //Console.WriteLine($"point:{point}");

        //                }
        //                //DispPolylinejHWindowControlEvent(points, Colors.Gray);
        //                hWindowModel.AddPolyline(points, Colors.Gray);

        //                if (!hRegion.Empty())
        //                {
        //                    //Console.WriteLine($"text value :");
        //                    string text = _3DLaserGlueInspection.Resources.LanguageDict.GlueHeight+":" + $"{data.胶高:0.00}\r\n"
        //                       + _3DLaserGlueInspection.Resources.LanguageDict.GlueWidth+":" + $"{data.胶宽:0.00}\r\n"
        //                       + _3DLaserGlueInspection.Resources.LanguageDict.Area+":" + $"{data.面积:0.00}";

        //                    //Console.WriteLine($"point :({data.column},{data.row})");
        //                    //DispTextInImageHWindowControlEvent(text, Colors.Black, (int)data.column, (int)data.row);
        //                    hWindowModel.AddTextBlock(text, Colors.White, (int)data.column+(int)(data.胶宽/2 * Vision.scaleSize), 
        //                        (int)data.row + (int)(data.胶高/2 * Vision.scaleSize));

        //                    //Console.WriteLine($"text result :");
        //                    //hWindowControl.DispTextInImage(text, data.row, data.column);
        //                    string textWindow1 = _3DLaserGlueInspection.Resources.LanguageDict.GlueWidth+":" + (bResult.胶宽 ? "OK" : "NG");
        //                    string textWindow2 = _3DLaserGlueInspection.Resources.LanguageDict.GlueHeight+":" + (bResult.胶高 ? "OK" : "NG");
        //                    string textWindow3 = _3DLaserGlueInspection.Resources.LanguageDict.Area+":" + (bResult.面积 ? "OK" : "NG");
        //                    string textWindow = textWindow1 + "\r\n" + textWindow2 + "\r\n" + textWindow3;
        //                    //Console.WriteLine($"point :({10},{10})");
        //                    //DispTextInImageHWindowControlEvent(textWindow, Colors.Black, 10, 10);
        //                    hWindowModel.AddTextBlock(textWindow, Colors.White, 10, 10);


        //                    //Console.WriteLine($"region :");

        //                    PointCollection regionPoints = new PointCollection();
        //                    for (int i = 0; i < hRegion.Rows; i++)
        //                    {
        //                        System.Windows.Point point = new System.Windows.Point();
        //                        point.X = hRegion.At<double>(i, 0);
        //                        point.Y = hRegion.At<double>(i, 1);
        //                        regionPoints.Add(point);
        //                        //Console.WriteLine($"point:{point}");
        //                    }

        //                    hWindowModel.AddPolygon(regionPoints, Colors.Red, "fill");

        //                    //DispPolygonjHWindowControlEvent(regionPoints, Colors.Red, "fill");

        //                    //Console.WriteLine($"regionSmallestRectangle :");
        //                    PointCollection regionSmallestRectangle2Points = new PointCollection();
        //                    for (int i = 0; i < hRegionSmallestRectangle2.Rows; i++)
        //                    {
        //                        System.Windows.Point point = new System.Windows.Point();
        //                        point.X = hRegionSmallestRectangle2.At<double>(i, 0);
        //                        point.Y = hRegionSmallestRectangle2.At<double>(i, 1);
        //                        regionSmallestRectangle2Points.Add(point);
        //                        //Console.WriteLine($"point:{point}");
        //                    }

        //                    //DispPolygonjHWindowControlEvent(regionSmallestRectangle2Points, Colors.Blue, "margin");
        //                    hWindowModel.AddPolygon(regionSmallestRectangle2Points, Colors.Blue, "margin");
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

        //private void AddCrossContour(int size, double rows, double cols, double angles, System.Windows.Media.Color color)
        //{
        //    PointCollection Points1 = new PointCollection();
        //    PointCollection Points2 = new PointCollection();

        //    System.Windows.Point p1 = new System.Windows.Point(cols + Math.Cos(angles / 180 * Math.PI) * size, rows + Math.Sin(angles / 180 * Math.PI) * size);
        //    System.Windows.Point p2 = new System.Windows.Point(cols + Math.Cos((angles + 180) / 180 * Math.PI) * size, rows + Math.Sin((angles + 180) / 180 * Math.PI) * size);
        //    System.Windows.Point p3 = new System.Windows.Point(cols + Math.Cos((angles + 90) / 180 * Math.PI) * size, rows + Math.Sin((angles + 90) / 180 * Math.PI) * size);
        //    System.Windows.Point p4 = new System.Windows.Point(cols + Math.Cos((angles + 270) / 180 * Math.PI) * size, rows + Math.Sin((angles + 270) / 180 * Math.PI) * size);
        //    Points1.Add(p1);
        //    Points1.Add(p2);
        //    Points2.Add(p3);
        //    Points2.Add(p4);

        //    hWindowModel.AddPolyline(Points1, color);
        //    hWindowModel.AddPolyline(Points2, color);
        //}

        // Seven-axis calibration changes Cam1ToBase with the current R7 value.
        // Keep prediction and error handling in one helper for all WindowVision paths.
        private bool TryPredictSevenAxisCam1ToBase(string cameraParamName, string cameraKey, double r7, out Mat cam1ToBase)
        {
            cam1ToBase = null;
            if (Params == null || !Params.SevenAxisCalibration.ContainsKey(cameraParamName)
                || !Params.SevenAxisCalibration[cameraParamName].TryGetValue(cameraKey, out SevenAxisCalibrationData calibration)
                || calibration == null)
            {
                System.Windows.Forms.MessageBox.Show("Seven-axis calibration is missing for " + cameraParamName + "/" + cameraKey + ".");
                return false;
            }
            if (!SevenAxisRobotSupport.TryPredictCam1ToBase(calibration, r7, out cam1ToBase, out string error))
            {
                System.Windows.Forms.MessageBox.Show("Seven-axis Cam1ToBase prediction failed: " + error);
                return false;
            }
            return true;
        }

        // CamHandEyeType 按相机参数组保存。这里必须读取当前车型对应的参数组，
        // 不能使用“所有相机中是否存在七轴相机”的全局判断。
        private bool TryGetCurrentCameraHandEyeType(out CameraHandEyeType handEyeType)
        {
            handEyeType = CameraHandEyeType.EyeInHand;
            if (Params == null || string.IsNullOrWhiteSpace(CamParamName)
                || !Params.CamHandEyeType.TryGetValue(CamParamName, out handEyeType))
            {
                System.Windows.Forms.MessageBox.Show("The hand-eye type of the current camera is missing.");
                return false;
            }

            return true;
        }

        // 七轴相机必须使用带 R7 的采集数据。普通相机可以读取带 R7 的文件，
        // 但后续坐标转换不会使用 R7。
        private bool ValidateCurrentCameraRobotPoseFormat(CameraHandEyeType handEyeType)
        {
            if (handEyeType != CameraHandEyeType.SevenAxis)
                return true;

            if (recordedRobotPoseHasR7 != true)
            {
                System.Windows.Forms.MessageBox.Show(
                    "The selected seven-axis camera requires robot pose data containing R7.");
                return false;
            }

            return true;
        }

        // robotPoseValues.xml 的格式由当前相机类型决定：普通相机为 7 个字段，
        // 七轴相机为 8 个字段。读取时严格校验，避免把 R7 误当成 PoseType。
        private static bool TryValidateRecordedRobotPoseFormat(
            IEnumerable<double[]> rawPoses, bool sevenAxis, out string error)
        {
            error = null;

            if (rawPoses == null)
            {
                error = "Recorded robot pose data is null.";
                return false;
            }

            int expectedLength = sevenAxis ? 8 : 7;
            int poseIndex = 0;
            foreach (double[] rawPose in rawPoses)
            {
                poseIndex++;
                if (rawPose == null || rawPose.Length != expectedLength)
                {
                    error = $"Robot pose {poseIndex} must contain exactly {expectedLength} values for the selected camera.";
                    return false;
                }
            }

            if (poseIndex == 0)
            {
                error = "Recorded robot pose data is empty.";
                return false;
            }

            return true;
        }
        private void TextBox_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
        {
            //判断输入是否正负号，小数点，或数字。
            e.Handled = new Regex(@"[^0-9+\-.]+").IsMatch(e.Text);

        }
        private void consecutiveNGCountNumericUpDown_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
        {
            e.Handled = new Regex(@"[^0-9]+").IsMatch(e.Text);
        }

        private void consecutiveNGCountNumericUpDown_LostFocus(object sender, RoutedEventArgs e)
        {
            if (cutSet != null)
            {
                // 空值、0、负数、粘贴的非整数及溢出值均恢复为最后一个有效值。
                consecutiveNGCountNumericUpDown.Text = cutSet.consecutiveNGCount.ToString();
            }
        }

        /// <summary>将有效的 X、Y 显示偏移写入当前检测段，并在已有轮廓或涂胶结果时直接重绘。</summary>
        /// <param name="sender">触发编辑的二维偏移输入框，两个输入框按同一组偏移读取。</param>
        /// <param name="e">WPF 文本变更事件，保留其原有处理状态。</param>
        /// <remarks>在 UI 线程调用；支持按当前区域格式输入带符号的毫米值，无法换算成可表示像素坐标的输入保留上次有效值。修改标记为待保存，重绘使用已有检测数据。</remarks>
        private void ShowOffset_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (cutSet == null || cutSetListBox.SelectedIndex < 0)
                return;

            // 绘图标注使用整数像素位置，限制换算后的偏移量，避免数值溢出。
            double limit = int.MaxValue / Math.Max(1.0, cutSet.scaleSize);
            if (!double.TryParse(showOffsetXTextBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double x)
                || !double.TryParse(showOffsetYTextBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double y)
                || !(Math.Abs(x) <= limit && Math.Abs(y) <= limit)
                || (cutSet.ShowOffsetX == x && cutSet.ShowOffsetY == y))
                return;

            cutSet.ShowOffsetX = x;
            cutSet.ShowOffsetY = y;
            isAlter = true;

            if (selectPictureListBox.SelectedIndex >= 0
                && (showImageComboBox.SelectedIndex == 1 || showImageComboBox.SelectedIndex == 3))
                showImageComboBox_SelectionChanged(null, null);
        }

        /// <summary>结束偏移编辑时，以当前检测段保存的有效毫米值回填失焦的输入框。</summary>
        /// <param name="sender">失去焦点的 X 或 Y 偏移输入框。</param>
        /// <param name="e">WPF 焦点事件，保留其原有处理状态。</param>
        /// <remarks>在 UI 线程调用；空白或尚未输入完整的数字恢复为上次有效值。</remarks>
        private void ShowOffset_LostFocus(object sender, RoutedEventArgs e)
        {
            if (cutSet == null || cutSetListBox.SelectedIndex < 0)
                return;

            if (sender == showOffsetXTextBox)
                showOffsetXTextBox.Text = cutSet.ShowOffsetX.ToString("R", CultureInfo.CurrentCulture);
            else if (sender == showOffsetYTextBox)
                showOffsetYTextBox.Text = cutSet.ShowOffsetY.ToString("R", CultureInfo.CurrentCulture);
        }

        private void finishCreatePolylineEven(PointCollection drawPoints)
        {
            var XLDData = set.XLDDatas[cutSetListBox.SelectedIndex];
            double[] controlRows = new double[drawPoints.Count];
            double[] controlCols = new double[drawPoints.Count];
            double[] knots = new double[drawPoints.Count];
            double[] rows = new double[drawPoints.Count];
            double[] cols = new double[drawPoints.Count];
            double[] tangents = new double[drawPoints.Count];
            isAlter = true;
            for (int i = 0; i < drawPoints.Count; i++)
            {
                controlRows[i] = drawPoints[i].Y;
                controlCols[i] = drawPoints[i].X;
            }
            if (drawPoints.Count > 0)
            {
                XLDData.ControlRows = controlRows;
                XLDData.ControlCols = controlCols;
                XLDData.Knots = knots;
                XLDData.Rows = rows;
                XLDData.Cols = cols;
                XLDData.Tangents = tangents;
                isAlter = true;
            }
            hWindowModel.finishCreatePolylineEventHandler -= finishCreatePolylineEven;

        }
        /// <summary>生成按当前位置复制到全部图片或指定范围的菜单，融合段的公差复制可同步到每个位置的全部相机。</summary>
        /// <param name="contextMenuStrip">要刷新菜单项的控件。</param>
        /// <param name="action">参数复制委托，依次接收目标和来源图片配置。</param>
        /// <param name="allFusionCameras">仅在融合段为 true 时逐位置更新全部相机，默认使用当前相机。</param>
        /// <remarks>由设置线程生成和执行菜单，复制更新当前配方内存数据。</remarks>
        private void CreateRightClickMenu(System.Windows.Controls.ContextMenu contextMenuStrip, Action<ImageSet, ImageSet> action,
            bool allFusionCameras = false)
        {
            if (contextMenuStrip.Items.Count > 0)
            {
                contextMenuStrip.Items.Clear();
            }
            if (cutSetListBox.SelectedIndex >= 0 && selectCamListBox.SelectedIndex >= 0 && selectPictureListBox.SelectedIndex >= 0)
            {
                var current = set.CutSets[cutSetListBox.SelectedIndex];
                var imageSets = current.imageSet[selectCamListBox.SelectedIndex];
                var dstImageSet = imageSets[selectPictureListBox.SelectedIndex];
                //复制至全部图片
                System.Windows.Controls.MenuItem toolAll = new System.Windows.Controls.MenuItem();
                toolAll.Header =  _3DLaserGlueInspection.Resources.LanguageDict.CopyToAllImages;
                toolAll.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(255, 0, 0, 0));
                toolAll.Click += (s0, e0) =>
                {
                    for (int parameter = 0; parameter < imageSets.Count; parameter++) CopyAt(parameter);
                };
                contextMenuStrip.Items.Add(toolAll);
                //复制至范围图片
                System.Windows.Controls.MenuItem toolRange = new System.Windows.Controls.MenuItem();
                toolRange.Header = _3DLaserGlueInspection.Resources.LanguageDict.CopyToRangeImage;
                toolRange.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(255, 0, 0, 0));
                toolRange.Click += (s, e) =>
                {
                    WindowCopy formCopy = new WindowCopy(selectPictureListBox.SelectedIndex, imageSets.Count - 1);
                    if ((bool)formCopy.ShowDialog())
                    {
                        int startID, endID;
                        startID = Math.Max(0, formCopy.startID);
                        startID = Math.Min(startID, imageSets.Count - 1);
                        endID = Math.Max(0, formCopy.endID);
                        endID = Math.Min(endID, imageSets.Count - 1);

                        for (int k = startID; k <= endID; k++)
                        {
                            CopyAt(k);
                        }
                    }
                };
                contextMenuStrip.Items.Add(toolRange);

                /// <summary>把菜单来源的设置复制到指定参数位置。</summary>
                /// <param name="parameter">从零开始的目标参数 ID，须在当前相机列表内。</param>
                void CopyAt(int parameter)
                {
                    if (current.UseLaserSectionFusion && allFusionCameras)
                        CopyFusionToleranceAt(current, parameter, dstImageSet, action);
                    else
                        action(imageSets[parameter], dstImageSet);
                }
            }
        }

        private void CopyOutline(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.轮廓检测 = dstImageSet.轮廓检测;
            isAlter = true;
        }

        /// <summary>
        /// 将基准线启用状态及其两组检测框复制到目标图片，并为每张图片保留独立的框对象。
        /// 检测框随启用基准线检测的右键复制操作一起复制，原图坐标标记和尺寸也同步复制，避免框坐标被误解。
        /// 融合段复制启用状态时，由当前相机取得目标位置的唯一基准线。
        /// </summary>
        /// <param name="srcImageSet">接收复制结果的目标图片参数；该对象的基准线状态与检测框会被修改。</param>
        /// <param name="dstImageSet">提供基准线启用状态、检测框及原图坐标信息的源图片参数。</param>
        /// <exception cref="System.NullReferenceException">任一参数为 null 时，读取或写入图片参数会失败。</exception>
        private void CopyUseBaseLine(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.isUseBaseLine = dstImageSet.isUseBaseLine;
            // 每张图片拥有独立的检测框，避免后续拖动或矫正影响其他图片。
            srcImageSet.baseLineRegion1 = CloneCorrectionRegion(dstImageSet.baseLineRegion1);
            srcImageSet.baseLineRegion2 = CloneCorrectionRegion(dstImageSet.baseLineRegion2);
            srcImageSet.baseLineInImageCoordinates = dstImageSet.baseLineInImageCoordinates;
            srcImageSet.baseLineImageWidth = dstImageSet.baseLineImageWidth;
            srcImageSet.baseLineImageHeight = dstImageSet.baseLineImageHeight;
            if (cutSet?.UseLaserSectionFusion == true && srcImageSet.isUseBaseLine && selectCamListBox.SelectedIndex >= 0)
            {
                int camera = selectCamListBox.SelectedIndex;
                int parameter = cutSet.imageSet[camera].IndexOf(srcImageSet);
                if (parameter >= 0) LaserSectionFusion.SelectBaseLine(cutSet, parameter, camera);
            }
            isAlter = true;
        }
        private void CopyUseHalfGlueWidth(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.isUseHalfGlueWidth = dstImageSet.isUseHalfGlueWidth;
            isAlter = true;
        }

        /// <summary>
        /// 将基准线侧别、忽略高度阈值和屏蔽区间复制到目标图片，不复制基准线检测框。
        /// 检测框由启用基准线检测控件的右键复制操作统一复制。
        /// </summary>
        /// <param name="srcImageSet">接收复制结果的目标图片参数；该对象的基准线检测设置会被修改。</param>
        /// <param name="dstImageSet">提供基准线侧别、忽略高度阈值及屏蔽区间的源图片参数。</param>
        /// <exception cref="System.NullReferenceException">任一参数为 null 时，读取或写入图片参数会失败。</exception>
        private void CopyBaseLine(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.glueWidthSide = dstImageSet.glueWidthSide;
            srcImageSet.distBaseLineThre = dstImageSet.distBaseLineThre;
            srcImageSet.distBaseLineRangeLower = dstImageSet.distBaseLineRangeLower;
            srcImageSet.distBaseLineRangeUpper = dstImageSet.distBaseLineRangeUpper;
            isAlter = true;
        }


        /// <summary>
        /// 把指定图像参数的气泡检测启用状态复制到当前图像参数。
        /// </summary>
        /// <param name="srcImageSet">当前需要被修改的图像参数。</param>
        /// <param name="dstImageSet">提供气泡检测启用状态的图像参数。</param>
        private void CopyUseBubble(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.isUseBubbleDet = dstImageSet.isUseBubbleDet;
            isAlter = true;
        }

        /// <summary>
        /// 把指定图像参数的气泡点间隔阈值复制到当前图像参数。
        /// </summary>
        /// <param name="srcImageSet">当前需要被修改的图像参数。</param>
        /// <param name="dstImageSet">提供气泡检测阈值的图像参数。</param>
        private void CopyBubble(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.bubblePointMinDistance = dstImageSet.bubblePointMinDistance;
            isAlter = true;
        }

        /// <summary>复制来源矩阵到目标参数，融合段同步目标位置的全部相机。</summary>
        /// <param name="srcImageSet">接收矩阵的目标帧；融合段用于定位目标参数 ID。</param>
        /// <param name="dstImageSet">提供原始精度矩阵的来源帧。</param>
        private void CopyCorrectionScaleSize(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            SizeCorrectionMatrix matrix = dstImageSet.GetSizeCorrectionMatrix();
            if (cutSet?.UseLaserSectionFusion == true)
            {
                int parameter = cutSet.imageSet[selectCamListBox.SelectedIndex].IndexOf(srcImageSet);
                if (parameter < 0) return;
                SetFusionCorrectionMatrix(cutSet, parameter, parameter, matrix);
            }
            else
                ApplyCorrectionMatrix(srcImageSet, matrix);

            isAlter = true;

        }
        private void CopyAngle(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.isUseAngleOpt = dstImageSet.isUseAngleOpt;
            isAlter = true;
        }

        private void CopyThre(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.minThreshold = dstImageSet.minThreshold;
            srcImageSet.laserMinWidth = dstImageSet.laserMinWidth;
            isAlter = true;
        }


        private void CopySingleFrame(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.单帧检测 = dstImageSet.单帧检测;

            isAlter = true;
        }

        private void Copy3DGlueDet(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet._3DGlueDet = dstImageSet._3DGlueDet;

            isAlter = true;
        }
        private void CopyToleranceRange(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.widthMin = dstImageSet.widthMin;
            srcImageSet.widthMax = dstImageSet.widthMax;
            srcImageSet.leftGlueWidthMin = dstImageSet.leftGlueWidthMin;
            srcImageSet.leftGlueWidthMax = dstImageSet.leftGlueWidthMax;
            srcImageSet.rightGlueWidthMin = dstImageSet.rightGlueWidthMin;
            srcImageSet.rightGlueWidthMax = dstImageSet.rightGlueWidthMax;
            srcImageSet.heightMin = dstImageSet.heightMin;
            srcImageSet.heightMax = dstImageSet.heightMax;
            srcImageSet.areaMin = dstImageSet.areaMin;
            srcImageSet.areaMax = dstImageSet.areaMax;
            isAlter = true;
        }
        private void CopyGreenToleranceRange(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.greenWidthMin = dstImageSet.greenWidthMin ?? dstImageSet.widthMin;
            srcImageSet.greenWidthMax = dstImageSet.greenWidthMax ?? dstImageSet.widthMax;
            srcImageSet.greenLeftGlueWidthMin = dstImageSet.greenLeftGlueWidthMin ?? dstImageSet.leftGlueWidthMin;
            srcImageSet.greenLeftGlueWidthMax = dstImageSet.greenLeftGlueWidthMax ?? dstImageSet.leftGlueWidthMax;
            srcImageSet.greenRightGlueWidthMin = dstImageSet.greenRightGlueWidthMin ?? dstImageSet.rightGlueWidthMin;
            srcImageSet.greenRightGlueWidthMax = dstImageSet.greenRightGlueWidthMax ?? dstImageSet.rightGlueWidthMax;
            srcImageSet.greenHeightMin = dstImageSet.greenHeightMin ?? dstImageSet.heightMin;
            srcImageSet.greenHeightMax = dstImageSet.greenHeightMax ?? dstImageSet.heightMax;
            srcImageSet.greenAreaMin = dstImageSet.greenAreaMin ?? dstImageSet.areaMin;
            srcImageSet.greenAreaMax = dstImageSet.greenAreaMax ?? dstImageSet.areaMax;
            isAlter = true;
        }

        /// <summary>将同一参数位置的黄色或绿色公差同步到已配置的全部相机。</summary>
        /// <param name="current">当前融合检测段。</param>
        /// <param name="parameter">从零开始的参数 ID，缺少该位置的相机跳过。</param>
        /// <param name="source">提供要同步的一组公差范围的来源帧。</param>
        /// <param name="copyRange">只复制对应颜色的公差，依次接收目标和来源帧。</param>
        private static void CopyFusionToleranceAt(CutSet current, int parameter, ImageSet source, Action<ImageSet, ImageSet> copyRange)
        {
            foreach (var camera in current.imageSet)
                if (parameter < camera.Count && camera[parameter] != null)
                    copyRange(camera[parameter], source);
        }
        private void CopyUseCrop(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.启用裁剪 = dstImageSet.启用裁剪;

            isAlter = true;
        }
        private void CopyCropRange(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.LeftX = dstImageSet.LeftX;
            srcImageSet.RightX = dstImageSet.RightX;
            srcImageSet.TopY = dstImageSet.TopY;
            srcImageSet.DownY = dstImageSet.DownY;
            isAlter = true;
        }
        private void CopyDiscreteDenoising(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.离散去噪 = dstImageSet.离散去噪;
            isAlter = true;
        }
        private void CopyDenoisingPara(ImageSet srcImageSet, ImageSet dstImageSet)
        {
            srcImageSet.分段距离 = dstImageSet.分段距离;
            srcImageSet.成段点数 = dstImageSet.成段点数;
            isAlter = true;
        }

        private void WindowVision_Loaded(object sender, RoutedEventArgs e)
        {
            // 翻译 ，未启用
            //GeneralFunc.ChangeLanguateFun(typeof(FormVision), this);
            string[] carNames = car.LoadName();

            for (int id = 0; id < carNames.Length; id++)
            {
                carTypeComboBox.Items.Add(carNames[id]);
            }
            Params.Load();

            showImageComboBox.SelectedIndex = 0;

            rubbish.Visibility = Visibility.Hidden;

        }


        private void DisposeWindowImages()
        {
            // 先解除显示控件对 BitmapImage 和绘制对象的引用。
            hWindowModel?.SetImageSource(null);
            hWindowModel?.ClearChildren();

            // hImage 是 Images 字典中当前图片的引用，不单独 Dispose，避免重复释放。
            hImage = null;
            foreach (var segmentImages in Images)
            {
                if (segmentImages == null)
                {
                    continue;
                }

                foreach (var cameraImages in segmentImages.Values)
                {
                    if (cameraImages == null)
                    {
                        continue;
                    }

                    foreach (var image in cameraImages.Values)
                    {
                        image?.Dispose();
                    }
                }
            }
            Images.Clear();
            ImageKeys.Clear();

            robotPoseMat?.Dispose();
            robotPoseMat = null;
            hXLDCont10mm?.Dispose();
            hXLDCont10mm = null;
            outMaxRegion?.Dispose();
            outMaxRegion = null;
            outRegionRectangle2?.Dispose();
            outRegionRectangle2 = null;
            hXLDCont10mm3D?.Dispose();
            hXLDCont10mm3D = null;
        }
        private void WindowVision_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (isCorrectingRange)
            {
                e.Cancel = true;
                return;
            }

            if (isAlter && set != null)
            {
                DialogResult dialogResult = System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.DoYouWantToSaveIt + " " + set.Name + " " + _3DLaserGlueInspection.Resources.LanguageDict.Para, _3DLaserGlueInspection.Resources.LanguageDict.Prompt, System.Windows.Forms.MessageBoxButtons.YesNoCancel, System.Windows.Forms.MessageBoxIcon.Warning);
                if (dialogResult == System.Windows.Forms.DialogResult.Yes)
                {
                    if (!set.Save())
                    {
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.SaveFailed + set.ErrMsg, _3DLaserGlueInspection.Resources.LanguageDict.Prompt, System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
                        e.Cancel = true;
                        return;
                    }
                    else
                    {
                        isAlter = false;
                    }
                }
                else if (dialogResult == System.Windows.Forms.DialogResult.Cancel)
                {
                    e.Cancel = true;
                    return;
                }
            }
            DisposeWindowImages();
            set?.Dispose();
            set = null;
        }

        private void CopyToAllPicture(object sender, RoutedEventArgs e)
        {

            //if (cutSetListBox.SelectedIndex >= 0 && selectCamListBox.SelectedIndex >= 0 && selectPictureListBox.SelectedIndex >= 0)
            //{
            //    var imageSets = set.CutSets[cutSetListBox.SelectedIndex].imageSet[selectCamListBox.SelectedIndex];
            //    //复制至全部图片
            //    ToolStripMenuItem toolAll = new ToolStripMenuItem();
            //    toolAll.Text = _3DLaserGlueInspection.Resources.LanguageDict.复制至全部图片");
            //    toolAll.Click += (s0, e0) =>
            //    {
            //        foreach (var imageSet in imageSets)
            //        {
            //            action.Invoke(imageSet);
            //        }
            //        contextMenuStrip.
            //    };
            //    contextMenuStrip.Items.Add(toolAll);
            //    //复制至范围图片
            //    ToolStripMenuItem toolRange = new ToolStripMenuItem();
            //    toolRange.Text = _3DLaserGlueInspection.Resources.LanguageDict.复制至范围图片");
            //    toolRange.Click += (s, e) =>
            //    {
            //        //FormCopy formCopy = new FormCopy(selectPictureListBox.SelectedIndex, imageSets.Count - 1);
            //        //if (formCopy.ShowDialog())
            //        //{
            //        //    for (int k = formCopy.起点; k <= formCopy.终点; k++)
            //        //    {
            //        //        action.Invoke(imageSets[k]);
            //        //    }
            //        //}
            //    };
            //    contextMenuStrip.Items.Add(toolRange);
            //}
        }
        /// <summary>订阅图片保存选项及清理时间变化，使用户修改进入当前产品的待保存配置。</summary>
        /// <remarks>仅在 UI 线程、控件已回填后调用；切换产品前须由 UnLoadUpDataSet 解除订阅。</remarks>
        void LoadUpDataSet()
        {
            saveNGImageCheck.Checked += UpDataSet;
            saveOKImageCheck.Checked += UpDataSet;
            saveNGImageCheck.Unchecked += UpDataSet;
            saveOKImageCheck.Unchecked += UpDataSet;

            saveImageDirTextBox.TextChanged += UpDataSet;
            imageCleanupHourComboBox.SelectionChanged += UpDataSet;
            imageCleanupMinuteComboBox.SelectionChanged += UpDataSet;
        }
        /// <summary>解除图片存储和清理时间的变化订阅，防止回填新产品控件时误改配置。</summary>
        /// <remarks>仅在 UI 线程调用；与 LoadUpDataSet 成对使用，不释放产品资源。</remarks>
        void UnLoadUpDataSet()
        {
            saveNGImageCheck.Checked -= UpDataSet;
            saveOKImageCheck.Checked -= UpDataSet;
            saveNGImageCheck.Unchecked -= UpDataSet;
            saveOKImageCheck.Unchecked -= UpDataSet;

            saveImageDirTextBox.TextChanged -= UpDataSet;
            imageCleanupHourComboBox.SelectionChanged -= UpDataSet;
            imageCleanupMinuteComboBox.SelectionChanged -= UpDataSet;
        }
        /// <summary>将图片保存开关、路径及有效的时分选择写入当前产品配置，并标记为未保存。</summary>
        /// <param name="sender">触发变化的控件；本方法统一读取所有图片保存控件，不依赖此参数。</param>
        /// <param name="e">文本、勾选或选择变化的事件信息；本方法不修改事件状态。</param>
        /// <remarks>仅在 UI 线程执行；没有选中产品时忽略，不直接写磁盘，后台服务只读取随后保存的配置。</remarks>
        void UpDataSet(object sender, EventArgs e)
        {
            if (set != null)
            {
                isAlter = true;
                set.OtherSet.SaveNGImage = (bool)saveNGImageCheck.IsChecked;
                set.OtherSet.SaveOKImage = (bool)saveOKImageCheck.IsChecked;
                set.OtherSet.SaveImagePath = saveImageDirTextBox.Text;
                if (imageCleanupHourComboBox.SelectedIndex >= 0 && imageCleanupMinuteComboBox.SelectedIndex >= 0)
                {
                    set.OtherSet.ImageCleanupHour = imageCleanupHourComboBox.SelectedIndex;
                    set.OtherSet.ImageCleanupMinute = imageCleanupMinuteComboBox.SelectedIndex;
                }
            }
        }

        /// <summary>订阅当前段的显示偏移及逐图参数控件变化，使编辑写入对应的检测段或图片参数。</summary>
        /// <remarks>仅在 UI 线程且参数回填完成后调用；与 UnLoadUpData 配对，避免切换图片时误写其他帧。</remarks>
        void LoadUpData()
        {
            useGlueRoiCheck.Checked += GlueRoiEnabledChanged;
            useGlueRoiCheck.Unchecked += GlueRoiEnabledChanged;
            enableCam1Check.Checked += UpData;
            enableCam2Check.Checked += UpData;
            enableCam3Check.Checked += UpData;
            enableCam4Check.Checked += UpData;
            enableCam1Check.Unchecked += UpData;
            enableCam2Check.Unchecked += UpData;
            enableCam3Check.Unchecked += UpData;
            enableCam4Check.Unchecked += UpData;
            imageCountNumericUpDown.TextChanged += numericUpDownImageNumUpData;
            showWidthNumericUpDown.TextChanged += UpData;
            showHeightNumericUpDown.TextChanged += UpData;
            showOffsetXTextBox.TextChanged += ShowOffset_TextChanged;
            showOffsetYTextBox.TextChanged += ShowOffset_TextChanged;
            colorLimitMaxNumericUpDown.TextChanged += UpData;
            colorLimitMinNumericUpDown.TextChanged += UpData;
            identificationSizeNumericUpDown.TextChanged += UpData;
            startImageIndexNumericUpDown.TextChanged += UpData;
            endImageIndexNumericUpDown.TextChanged += UpData;

            //胶长检测
            glueLenthMaxNumericUpDown.TextChanged += UpData;
            glueLenthMinNumericUpDown.TextChanged += UpData;
            glueLenthEndDetIDNumericUpDown.TextChanged += UpData;
            glueLenthStartDetIDNumericUpDown.TextChanged += UpData;
            glueWidthThreNumericUpDown.TextChanged += UpData;
            useOverlappingAdhesiveLehgthDetecctCheck.Checked += UpData;
            consecutiveNGCountNumericUpDown.TextChanged += UpData;



            outlineCheck.Checked += UpData;
            outlineCheck.Unchecked += UpData;

            threNumericUpDown.TextChanged += UpData;
            laserMinWidthNumericUpDown.TextChanged += UpData;

            singleFrameCheck.Checked += UpData;
            singleFrameCheck.Unchecked += UpData;
            _3DCloudDetCheck.Checked += UpData;
            _3DCloudDetCheck.Unchecked += UpData;

            glueWidthMinNumericUpDown.TextChanged += UpData;
            glueWidthMaxNumericUpDown.TextChanged += UpData;
            leftGlueWidthMinNumericUpDown.TextChanged += UpData;
            leftGlueWidthMaxNumericUpDown.TextChanged += UpData;
            rightGlueWidthMinNumericUpDown.TextChanged += UpData;
            rightGlueWidthMaxNumericUpDown.TextChanged += UpData;
            glueHeightMinNumericUpDown.TextChanged += UpData;
            glueHeightMaxNumericUpDown.TextChanged += UpData;
            glueAreaMinNumericUpDown.TextChanged += UpData;
            glueAreaMaxNumericUpDown.TextChanged += UpData;
            greenGlueWidthMinNumericUpDown.TextChanged += UpData;
            greenGlueWidthMaxNumericUpDown.TextChanged += UpData;
            greenLeftGlueWidthMinNumericUpDown.TextChanged += UpData;
            greenLeftGlueWidthMaxNumericUpDown.TextChanged += UpData;
            greenRightGlueWidthMinNumericUpDown.TextChanged += UpData;
            greenRightGlueWidthMaxNumericUpDown.TextChanged += UpData;
            greenGlueHeightMinNumericUpDown.TextChanged += UpData;
            greenGlueHeightMaxNumericUpDown.TextChanged += UpData;
            greenGlueAreaMinNumericUpDown.TextChanged += UpData;
            greenGlueAreaMaxNumericUpDown.TextChanged += UpData;
            useCroppintCheck.Checked += UpData;
            useCroppintCheck.Unchecked += UpData;

            leftRangeMinNumericUpDown.TextChanged += UpData;
            leftRangeMaxNumericUpDown.TextChanged += UpData;
            topRangeMinNumericUpDown.TextChanged += UpData;
            topRangeMaxNumericUpDown.TextChanged += UpData;

            //correctionScaleSizeXNumericUpDown.TextChanged += UpData;
            //correctionScaleSizeYNumericUpDown.TextChanged += UpData;


            useDiscreteDenoisingCheck.Checked += UpData;
            useDiscreteDenoisingCheck.Unchecked += UpData;

            discreteDenoisingDistNumericUpDown.TextChanged += UpData;
            discreteDenoisingCountNumericUpDown.TextChanged += UpData;


            scaleSizeNumericUpDown.TextChanged += UpData;
            isUseAngleOptCheck.Checked += UpData;
            isUseAngleOptCheck.Unchecked += UpData;

            coefficientSharingCheck.Checked += UpData;
            coefficientSharingCheck.Unchecked += UpData;

            useBaseLineDetCheck.Checked += UpData;
            useBaseLineDetCheck.Unchecked += UpData;
            useHalfGlueWidthCheck.Checked += UpData;
            useHalfGlueWidthCheck.Unchecked += UpData;
            glueWidthSideComboBox.SelectionChanged += UpData;

            IgnoreHighNumericUpDown.TextChanged += UpData;
            baseLineRangeLowerNumericUpDown.TextChanged += UpData;
            baseLineRangeUpperNumericUpDown.TextChanged += UpData;

            useBubbleDetCheck.Checked += UpData;
            useBubbleDetCheck.Unchecked += UpData;
            bubblePointMinDistanceNumericUpDown.TextChanged += UpData;


        }
        /// <summary>解除当前段的显示偏移及逐图参数控件变化订阅，避免回填期间触发配置修改。</summary>
        /// <remarks>仅在 UI 线程、切换图片参数前调用；不释放图像，也不清除参数。</remarks>
        void UnLoadUpData()
        {
            useGlueRoiCheck.Checked -= GlueRoiEnabledChanged;
            useGlueRoiCheck.Unchecked -= GlueRoiEnabledChanged;
            enableCam1Check.Checked -= UpData;
            enableCam2Check.Checked -= UpData;
            enableCam3Check.Checked -= UpData;
            enableCam4Check.Checked -= UpData;
            enableCam1Check.Unchecked -= UpData;
            enableCam2Check.Unchecked -= UpData;
            enableCam3Check.Unchecked -= UpData;
            enableCam4Check.Unchecked -= UpData;
            imageCountNumericUpDown.TextChanged -= numericUpDownImageNumUpData;
            showWidthNumericUpDown.TextChanged -= UpData;
            showHeightNumericUpDown.TextChanged -= UpData;
            showOffsetXTextBox.TextChanged -= ShowOffset_TextChanged;
            showOffsetYTextBox.TextChanged -= ShowOffset_TextChanged;
            colorLimitMaxNumericUpDown.TextChanged -= UpData;
            colorLimitMinNumericUpDown.TextChanged -= UpData;
            identificationSizeNumericUpDown.TextChanged -= UpData;
            startImageIndexNumericUpDown.TextChanged -= UpData;
            endImageIndexNumericUpDown.TextChanged -= UpData;

            outlineCheck.Checked -= UpData;
            outlineCheck.Unchecked -= UpData;

            threNumericUpDown.TextChanged -= UpData;
            laserMinWidthNumericUpDown.TextChanged -= UpData;

            singleFrameCheck.Checked -= UpData;
            singleFrameCheck.Unchecked -= UpData;
            _3DCloudDetCheck.Checked -= UpData;
            _3DCloudDetCheck.Unchecked -= UpData;

            glueWidthMinNumericUpDown.TextChanged -= UpData;
            glueWidthMaxNumericUpDown.TextChanged -= UpData;
            leftGlueWidthMinNumericUpDown.TextChanged -= UpData;
            leftGlueWidthMaxNumericUpDown.TextChanged -= UpData;
            rightGlueWidthMinNumericUpDown.TextChanged -= UpData;
            rightGlueWidthMaxNumericUpDown.TextChanged -= UpData;
            glueHeightMinNumericUpDown.TextChanged -= UpData;
            glueHeightMaxNumericUpDown.TextChanged -= UpData;
            glueAreaMinNumericUpDown.TextChanged -= UpData;
            glueAreaMaxNumericUpDown.TextChanged -= UpData;
            greenGlueWidthMinNumericUpDown.TextChanged -= UpData;
            greenGlueWidthMaxNumericUpDown.TextChanged -= UpData;
            greenLeftGlueWidthMinNumericUpDown.TextChanged -= UpData;
            greenLeftGlueWidthMaxNumericUpDown.TextChanged -= UpData;
            greenRightGlueWidthMinNumericUpDown.TextChanged -= UpData;
            greenRightGlueWidthMaxNumericUpDown.TextChanged -= UpData;
            greenGlueHeightMinNumericUpDown.TextChanged -= UpData;
            greenGlueHeightMaxNumericUpDown.TextChanged -= UpData;
            greenGlueAreaMinNumericUpDown.TextChanged -= UpData;
            greenGlueAreaMaxNumericUpDown.TextChanged -= UpData;
            useCroppintCheck.Checked -= UpData;
            useCroppintCheck.Unchecked -= UpData;

            leftRangeMinNumericUpDown.TextChanged -= UpData;
            leftRangeMaxNumericUpDown.TextChanged -= UpData;
            topRangeMinNumericUpDown.TextChanged -= UpData;
            topRangeMaxNumericUpDown.TextChanged -= UpData;

            //correctionScaleSizeXNumericUpDown.TextChanged -= UpData;
            //correctionScaleSizeYNumericUpDown.TextChanged -= UpData;

            useDiscreteDenoisingCheck.Checked -= UpData;
            useDiscreteDenoisingCheck.Unchecked -= UpData;

            discreteDenoisingDistNumericUpDown.TextChanged -= UpData;
            discreteDenoisingCountNumericUpDown.TextChanged -= UpData;

            scaleSizeNumericUpDown.TextChanged -= UpData;
            isUseAngleOptCheck.Checked -= UpData;
            isUseAngleOptCheck.Unchecked -= UpData;

            coefficientSharingCheck.Checked -= UpData;
            coefficientSharingCheck.Unchecked -= UpData;

            //胶长检测
            glueLenthMaxNumericUpDown.TextChanged -= UpData;
            glueLenthMinNumericUpDown.TextChanged -= UpData;
            glueLenthEndDetIDNumericUpDown.TextChanged -= UpData;
            glueLenthStartDetIDNumericUpDown.TextChanged -= UpData;
            glueWidthThreNumericUpDown.TextChanged -= UpData;
            useOverlappingAdhesiveLehgthDetecctCheck.Checked -= UpData;
            consecutiveNGCountNumericUpDown.TextChanged -= UpData;


            useBaseLineDetCheck.Checked -= UpData;
            useBaseLineDetCheck.Unchecked -= UpData;
            useHalfGlueWidthCheck.Checked -= UpData;
            useHalfGlueWidthCheck.Unchecked -= UpData;
            glueWidthSideComboBox.SelectionChanged -= UpData;

            IgnoreHighNumericUpDown.TextChanged -= UpData;
            baseLineRangeLowerNumericUpDown.TextChanged -= UpData;
            baseLineRangeUpperNumericUpDown.TextChanged -= UpData;

            useBubbleDetCheck.Checked -= UpData;
            useBubbleDetCheck.Unchecked -= UpData;
            bubblePointMinDistanceNumericUpDown.TextChanged -= UpData;


        }
        /// <summary>保存检测参数并同步显示。融合段同步当前位置的公差，维护唯一基准线，在可能改变选机时刷新预览。</summary>
        /// <param name="sender">产生修改的控件，用于区分相机启用、基准线、检测开关和 ROI 更新。</param>
        /// <param name="e">控件改变事件，按只读使用。</param>
        /// <remarks>只在 UI 线程执行；控件回填和拖动过程分别通过原有订阅及 ROI 状态防止重复写入。</remarks>
        void UpData(object sender, EventArgs e)
        {
            if (isUpdatingRoiControls) return;
            if (cutSetListBox.SelectedIndex >= 0)
            {
                var cutSet = set.CutSets[cutSetListBox.SelectedIndex];
                if (cutSet != null)
                {
                    isAlter = true;
                    cutSet.CamEnabled[0] = (bool)enableCam1Check.IsChecked;
                    cutSet.CamEnabled[1] = (bool)enableCam2Check.IsChecked;
                    cutSet.CamEnabled[2] = (bool)enableCam3Check.IsChecked;
                    cutSet.CamEnabled[3] = (bool)enableCam4Check.IsChecked;

                    //cutSet.isUseAngleOpt = (bool)isUseAngleOptCheck.IsChecked;

                    cutSet.isCoefficientSharing = (bool)coefficientSharingCheck.IsChecked;

                    if (int.TryParse(consecutiveNGCountNumericUpDown.Text, out int consecutiveNGCount) && consecutiveNGCount > 0)
                    {
                        cutSet.consecutiveNGCount = consecutiveNGCount;
                    }

                    try
                    {
                        cutSet.ShowWidth = Convert.ToInt32(showWidthNumericUpDown.Text);
                        cutSet.ShowHeight = Convert.ToInt32(showHeightNumericUpDown.Text);
                        cutSet.ShowColorMax = Convert.ToDouble(colorLimitMaxNumericUpDown.Text);
                        cutSet.ShowColorMin = Convert.ToDouble(colorLimitMinNumericUpDown.Text);
                        cutSet.Size = Convert.ToInt32(identificationSizeNumericUpDown.Text);
                        cutSet.StartImageIndex = Convert.ToInt32(startImageIndexNumericUpDown.Text);
                        cutSet.EndImageIndex = Convert.ToInt32(endImageIndexNumericUpDown.Text);

                        cutSet.scaleSize = Convert.ToInt32(scaleSizeNumericUpDown.Text);

                        // 胶长检测
                        cutSet.glueWidthThre =  Convert.ToDouble(glueWidthThreNumericUpDown.Text);
                        cutSet.glueLenthMin = Convert.ToDouble(glueLenthMinNumericUpDown.Text);
                        cutSet.glueLenthMax = Convert.ToDouble(glueLenthMaxNumericUpDown.Text);
                        cutSet.glueStartID = Convert.ToInt32(glueLenthStartDetIDNumericUpDown.Text);
                        cutSet.glueEndID = Convert.ToInt32(glueLenthEndDetIDNumericUpDown.Text);
                        cutSet.glueLenthDetEnable = (bool)useOverlappingAdhesiveLehgthDetecctCheck.IsChecked;
                        
                    }
                    catch (Exception)
                    {

                    }


                    if (selectCamListBox.SelectedIndex >= 0 && selectPictureListBox.SelectedIndex >= 0)
                    {
                        var imageSet = cutSet.imageSet[selectCamListBox.SelectedIndex][selectPictureListBox.SelectedIndex];

                        Copy(imageSet);
                        if (cutSet.UseLaserSectionFusion)
                        {
                            if (sender is System.Windows.Controls.TextBox changedRange && double.TryParse(changedRange.Text, out _))
                            {
                                if (toleranceRangeGrid.IsAncestorOf(changedRange))
                                    CopyFusionToleranceAt(cutSet, selectPictureListBox.SelectedIndex, imageSet, CopyToleranceRange);
                                else if (greenToleranceRangeGrid.IsAncestorOf(changedRange))
                                    CopyFusionToleranceAt(cutSet, selectPictureListBox.SelectedIndex, imageSet, CopyGreenToleranceRange);
                            }
                            if (ReferenceEquals(sender, useBaseLineDetCheck) && imageSet.isUseBaseLine)
                                LaserSectionFusion.SelectBaseLine(cutSet, selectPictureListBox.SelectedIndex, selectCamListBox.SelectedIndex);
                            if (ReferenceEquals(sender, useBaseLineDetCheck) || ReferenceEquals(sender, outlineCheck)
                                || ReferenceEquals(sender, _3DCloudDetCheck) || ReferenceEquals(sender, enableCam1Check)
                                || ReferenceEquals(sender, enableCam2Check) || ReferenceEquals(sender, enableCam3Check)
                                || ReferenceEquals(sender, enableCam4Check))
                                UpdateFusionPreview(showImageComboBox.SelectedIndex == LaserSectionView);
                        }
                        if (ReferenceEquals(this.imageSet, imageSet) && (ReferenceEquals(sender, leftRangeMinNumericUpDown)
                            || ReferenceEquals(sender, leftRangeMaxNumericUpDown) || ReferenceEquals(sender, topRangeMinNumericUpDown)
                            || ReferenceEquals(sender, topRangeMaxNumericUpDown)))
                        {
                            RefreshRoiRegion();
                            UpdateRoiSizeLabels();
                        }
                    }
                }
            }
        }
        /// <summary>将当前界面可编辑值写入指定图片参数；裁剪坐标与三位小数的回显相同时保留原始精度。</summary>
        /// <param name="imageSet">接收控件值的图片参数，不允许为空；几何框由各自的保存或复制逻辑处理。</param>
        /// <remarks>仅在 UI 线程调用；同步更新参数但不直接写入文件，沿用原有数值输入错误处理。</remarks>
        private void Copy(ImageSet imageSet)
        {
            try
            {
                imageSet.轮廓检测 = (bool)outlineCheck.IsChecked;
                imageSet.minThreshold = Convert.ToDouble(threNumericUpDown.Text);
                imageSet.laserMinWidth = Convert.ToInt32(laserMinWidthNumericUpDown.Text);

                imageSet.单帧检测 = (bool)singleFrameCheck.IsChecked;
                imageSet._3DGlueDet = (bool)_3DCloudDetCheck.IsChecked;
                imageSet.widthMin = Convert.ToDouble(glueWidthMinNumericUpDown.Text);
                imageSet.widthMax = Convert.ToDouble(glueWidthMaxNumericUpDown.Text);
                imageSet.leftGlueWidthMin = Convert.ToDouble(leftGlueWidthMinNumericUpDown.Text);
                imageSet.leftGlueWidthMax = Convert.ToDouble(leftGlueWidthMaxNumericUpDown.Text);
                imageSet.rightGlueWidthMin = Convert.ToDouble(rightGlueWidthMinNumericUpDown.Text);
                imageSet.rightGlueWidthMax = Convert.ToDouble(rightGlueWidthMaxNumericUpDown.Text);
                imageSet.heightMin = Convert.ToDouble(glueHeightMinNumericUpDown.Text);
                imageSet.heightMax = Convert.ToDouble(glueHeightMaxNumericUpDown.Text);
                imageSet.areaMin = Convert.ToDouble(glueAreaMinNumericUpDown.Text);
                imageSet.areaMax = Convert.ToDouble(glueAreaMaxNumericUpDown.Text);
                imageSet.greenWidthMin = Convert.ToDouble(greenGlueWidthMinNumericUpDown.Text);
                imageSet.greenWidthMax = Convert.ToDouble(greenGlueWidthMaxNumericUpDown.Text);
                imageSet.greenLeftGlueWidthMin = Convert.ToDouble(greenLeftGlueWidthMinNumericUpDown.Text);
                imageSet.greenLeftGlueWidthMax = Convert.ToDouble(greenLeftGlueWidthMaxNumericUpDown.Text);
                imageSet.greenRightGlueWidthMin = Convert.ToDouble(greenRightGlueWidthMinNumericUpDown.Text);
                imageSet.greenRightGlueWidthMax = Convert.ToDouble(greenRightGlueWidthMaxNumericUpDown.Text);
                imageSet.greenHeightMin = Convert.ToDouble(greenGlueHeightMinNumericUpDown.Text);
                imageSet.greenHeightMax = Convert.ToDouble(greenGlueHeightMaxNumericUpDown.Text);
                imageSet.greenAreaMin = Convert.ToDouble(greenGlueAreaMinNumericUpDown.Text);
                imageSet.greenAreaMax = Convert.ToDouble(greenGlueAreaMaxNumericUpDown.Text);
                imageSet.启用裁剪 = (bool)useCroppintCheck.IsChecked;
                imageSet.isUseGlueRoi = useGlueRoiCheck.IsChecked == true;
                imageSet.LeftX = ReadCropBound(leftRangeMinNumericUpDown.Text, imageSet.LeftX);
                imageSet.RightX = ReadCropBound(leftRangeMaxNumericUpDown.Text, imageSet.RightX);
                imageSet.TopY = ReadCropBound(topRangeMinNumericUpDown.Text, imageSet.TopY);
                imageSet.DownY = ReadCropBound(topRangeMaxNumericUpDown.Text, imageSet.DownY);
                imageSet.离散去噪 = (bool)useDiscreteDenoisingCheck.IsChecked;
                imageSet.分段距离 = Convert.ToDouble(discreteDenoisingDistNumericUpDown.Text);
                imageSet.成段点数 = Convert.ToInt32(discreteDenoisingCountNumericUpDown.Text);

                imageSet.isUseAngleOpt = (bool)isUseAngleOptCheck.IsChecked;

                //imageSet.correctionScaleSizeX = Convert.ToDouble(correctionScaleSizeXNumericUpDown.Text);
                //imageSet.correctionScaleSizeY = Convert.ToDouble(correctionScaleSizeYNumericUpDown.Text);



                imageSet.isUseBaseLine = (bool)useBaseLineDetCheck.IsChecked;
                imageSet.isUseHalfGlueWidth = useHalfGlueWidthCheck.IsChecked == true;
                imageSet.glueWidthSide = glueWidthSideComboBox.SelectedIndex == 1 ? 2 : 1;
                imageSet.distBaseLineThre = Convert.ToDouble(IgnoreHighNumericUpDown.Text);
                imageSet.distBaseLineRangeLower = Convert.ToDouble(baseLineRangeLowerNumericUpDown.Text);
                imageSet.distBaseLineRangeUpper = Convert.ToDouble(baseLineRangeUpperNumericUpDown.Text);

                // 保存气泡检测开关和点间隔阈值到 ImageSet。
                imageSet.isUseBubbleDet = (bool)useBubbleDetCheck.IsChecked;
                imageSet.bubblePointMinDistance = Convert.ToDouble(bubblePointMinDistanceNumericUpDown.Text);


    }
            catch (Exception ex)
            {
            }

        }

        /// <summary>
        /// 在相机或参数位置变化后，保存原参数的拖动框，再按临时映射加载实际图片和位姿。
        /// 参数加载独立于采集图像和机器人位姿，保证未加载采集数据时也能显示及保存移动后的图片参数。
        /// 二维位置视图由自己的刷新流程处理，即使选中行暂缺原图也保留底图用于浏览。
        /// 当前和上一帧位姿有效时，使用传感器中心标定计算中心 XY 平面的投影夹角；数值回显中的裁剪坐标和夹角保留三位小数。
        /// 融合段按 Cam1 配帧，刷新原始投影夹角，并按当前画面更新截面预览、基准线提示或正式检测结果。
        /// </summary>
        /// <remarks>
        /// 必须在 UI 线程调用；会更新当前图像和参数引用、控件事件订阅及显示框。
        /// 图像由 Images 集合持有，本方法只切换引用，不释放图像；选中项无效时清空相应视图和参数引用。
        /// </remarks>
        void SelectedCamAndImage()
        {
            if (refreshingParameterImages) return;
            // 列表索引已经改变，但 imageSet 和 hImage 仍属于上一张；必须先保存再加载。
            SaveOriginalImageRegions();
            hWindowModel.RemoveRect("detRect");
            hWindowModel.RemoveRect("baseLineRegion1");
            hWindowModel.RemoveRect("baseLineRegion2");
            hWindowModel.RemoveRect(GlueRoiId);
            camKey = null;
            bool existImage = false;
            bool showPara = false;
            int actualImageId = GetAlignedImageId(cutSetListBox.SelectedIndex, selectCamListBox.SelectedIndex, selectPictureListBox.SelectedIndex);
            currentRobotPose = null;
            lastRobotPose = null;


            if (cutSetListBox.SelectedIndex >= 0 && selectCamListBox.SelectedIndex >= 0 && actualImageId >= 0)
            {
                
                //图片更新
                try
                {
                    camKey = $"Cam{selectCamListBox.SelectedIndex + 1}";
                    if (ImageKeys.Count > cutSetListBox.SelectedIndex && ImageKeys[cutSetListBox.SelectedIndex].ContainsKey(camKey) && ImageKeys[cutSetListBox.SelectedIndex][camKey].Count > actualImageId)
                    {
                        long imageKey = ImageKeys[cutSetListBox.SelectedIndex][camKey][actualImageId];


                        hImage = Images[cutSetListBox.SelectedIndex][camKey][imageKey];
                        if (hImage != null)
                        {
                            //hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(hImage).Clone());
                            //showImageComboBox.SelectedIndex = -1;
                            //showImageComboBox.SelectedIndex = 0;
                            existImage = true;
                        }

                        robotAndCamAngleNumericUpDown.Text = "NaN";
                        robotAndCamAngle = double.NaN;
                        if (robotPoseKeys.Count == 0) goto showImageEnd;


                        //获取当前图片的机器人位姿
                        for (int i = 0; i < robotPoseKeys.Count; i++)
                        {
                            if (robotPoseKeys[i] > imageKey)
                            {
                                if (i > 0)
                                {
                                    HMatrixTransform.mathHPose(robotPoseValues[i - 1],
                                                        robotPoseValues[i], out currentRobotPose,
                                                        (imageKey - robotPoseKeys[i - 1]) /
                                                        (double)(robotPoseKeys[i] - robotPoseKeys[i - 1])
                                                        );
                                    break;
                                }
                                else
                                {
                                    currentRobotPose = null;
                                }
                            }
                        }

                        //如果是第一张图片，不用进行检测
                        if (actualImageId > 0)
                        {
                            //先获取上一张图片的机器人位姿
                            long lastImageKey = ImageKeys[cutSetListBox.SelectedIndex][camKey][actualImageId - 1];

                            for (int i = 0; i < robotPoseKeys.Count; i++)
                            {
                                if (robotPoseKeys[i] > lastImageKey)
                                {
                                    if (i > 0)
                                    {
                                        HMatrixTransform.mathHPose(robotPoseValues[i - 1],
                                                            robotPoseValues[i], out lastRobotPose,
                                                            (lastImageKey - robotPoseKeys[i - 1]) /
                                                            (double)(robotPoseKeys[i] - robotPoseKeys[i - 1])
                                                            );
                                        break;
                                    }
                                    else
                                    {
                                        lastRobotPose = null;
                                    }
                                }
                            }                            
                        }
                        else
                        {
                            //currentRobotPose = null;
                            lastRobotPose = null;

                            goto showImageEnd;
                        }
                        

                        //夹角计算

                        Mat Cam1ToTool = new Mat();
                        Mat Cam1ToBase = new Mat();
                        Mat CamToTool = new Mat();
                        Mat CamToBase = new Mat();
                        if (CamParamName == null || camKey == null
                           || !Params.CamToCam1.TryGetValue(CamParamName, out var CamToCam1s) || !CamToCam1s.TryGetValue(camKey, out Mat CamToCam1))
                        {
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara);
                            return;
                        }

                        if (!Params.CenterToCam1.TryGetValue(CamParamName, out var centersToCam1)
                            || !centersToCam1.TryGetValue(camKey, out Mat CenterToCam1))
                        {
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara + ":CenterToCam1");
                            return;
                        }

                        if (!TryGetCurrentCameraHandEyeType(out CameraHandEyeType handEyeType)
                            || !ValidateCurrentCameraRobotPoseFormat(handEyeType))
                        {
                            return;
                        }
                        if (handEyeType == CameraHandEyeType.SevenAxis && currentRobotPose == null)
                        {
                            System.Windows.Forms.MessageBox.Show("The current image has no valid robot pose containing R7.");
                            return;
                        }

                        if (handEyeType == CameraHandEyeType.EyeInHand)
                        {
                            if (!Params.Cam1ToTool.TryGetValue(CamParamName, out var CamToTools) || !CamToTools.TryGetValue(camKey, out Cam1ToTool))
                            {
                                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara +$":Cam1ToTool");
                                return;
                            }
                            //Cam1ToTool = Params.Cam1ToTool[CamParamName][camKey];
                            CamToTool = Cam1ToTool * CamToCam1;
                        }
                        else if (handEyeType == CameraHandEyeType.SevenAxis)
                        {
                            if (!TryPredictSevenAxisCam1ToBase(CamParamName, camKey, currentRobotPose.R7, out Cam1ToBase))
                                return;
                            CamToBase = Cam1ToBase * CamToCam1;
                        }
                        else
                        {
                            if (!Params.Cam1ToBase.TryGetValue(CamParamName, out var Cam1ToBases) || !Cam1ToBases.TryGetValue(camKey, out Cam1ToBase))
                            {
                                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara + $":Cam1ToBase");
                                return;
                            }
                            //眼在手外，求Cam1ToTool,需要机器人pose才可以完成转换
                            //Cam1ToBase = Params.Cam1ToBase[CamParamName][camKey];
                            CamToBase = Cam1ToBase * CamToCam1;

                        }


                        robotAndCamAngle = Vision.GetRobotAndCamAngle(SevenAxisRobotSupport.GetLegacyAngleType(handEyeType), CamToCam1, CenterToCam1, Cam1ToBase, CamToTool, currentRobotPose, lastRobotPose, null);


                        robotAndCamAngleNumericUpDown.Text = robotAndCamAngle.ToString("F3");
                       

                    }
                }
                catch (Exception ex)
                {
                    //System.Windows.Forms.MessageBox.Show(ex.ToString());
                }
            showImageEnd:
                ;
            }

            // 图片参数不依赖采集数据，离线移动后也必须刷新控件，防止保存时将旧控件值写回。
            if (set != null && cutSetListBox.SelectedIndex >= 0 && selectCamListBox.SelectedIndex >= 0
                && selectPictureListBox.SelectedIndex >= 0)
            {
                //参数更新
                try
                {
                    var imageSet = set.CutSets[cutSetListBox.SelectedIndex].imageSet[selectCamListBox.SelectedIndex][selectPictureListBox.SelectedIndex];
                    UnLoadUpData();
                    outlineCheck.IsChecked = imageSet.轮廓检测;
                    threNumericUpDown.Text = imageSet.minThreshold.ToString();
                    laserMinWidthNumericUpDown.Text = imageSet.laserMinWidth.ToString();
                    singleFrameCheck.IsChecked = imageSet.单帧检测;
                    _3DCloudDetCheck.IsChecked = imageSet._3DGlueDet;
                    glueWidthMinNumericUpDown.Text = imageSet.widthMin.ToString();
                    glueWidthMaxNumericUpDown.Text = imageSet.widthMax.ToString();
                    leftGlueWidthMinNumericUpDown.Text = imageSet.leftGlueWidthMin.ToString();
                    leftGlueWidthMaxNumericUpDown.Text = imageSet.leftGlueWidthMax.ToString();
                    rightGlueWidthMinNumericUpDown.Text = imageSet.rightGlueWidthMin.ToString();
                    rightGlueWidthMaxNumericUpDown.Text = imageSet.rightGlueWidthMax.ToString();
                    glueHeightMinNumericUpDown.Text = imageSet.heightMin.ToString();
                    glueHeightMaxNumericUpDown.Text = imageSet.heightMax.ToString();
                    glueAreaMinNumericUpDown.Text = imageSet.areaMin.ToString();
                    glueAreaMaxNumericUpDown.Text = imageSet.areaMax.ToString();
                    greenGlueWidthMinNumericUpDown.Text = (imageSet.greenWidthMin ?? imageSet.widthMin).ToString();
                    greenGlueWidthMaxNumericUpDown.Text = (imageSet.greenWidthMax ?? imageSet.widthMax).ToString();
                    greenLeftGlueWidthMinNumericUpDown.Text = (imageSet.greenLeftGlueWidthMin ?? imageSet.leftGlueWidthMin).ToString();
                    greenLeftGlueWidthMaxNumericUpDown.Text = (imageSet.greenLeftGlueWidthMax ?? imageSet.leftGlueWidthMax).ToString();
                    greenRightGlueWidthMinNumericUpDown.Text = (imageSet.greenRightGlueWidthMin ?? imageSet.rightGlueWidthMin).ToString();
                    greenRightGlueWidthMaxNumericUpDown.Text = (imageSet.greenRightGlueWidthMax ?? imageSet.rightGlueWidthMax).ToString();
                    greenGlueHeightMinNumericUpDown.Text = (imageSet.greenHeightMin ?? imageSet.heightMin).ToString();
                    greenGlueHeightMaxNumericUpDown.Text = (imageSet.greenHeightMax ?? imageSet.heightMax).ToString();
                    greenGlueAreaMinNumericUpDown.Text = (imageSet.greenAreaMin ?? imageSet.areaMin).ToString();
                    greenGlueAreaMaxNumericUpDown.Text = (imageSet.greenAreaMax ?? imageSet.areaMax).ToString();
                    useCroppintCheck.IsChecked = imageSet.启用裁剪;
                    useGlueRoiCheck.IsChecked = imageSet.isUseGlueRoi;
                    ShowCropBounds(imageSet);
                    useDiscreteDenoisingCheck.IsChecked = imageSet.离散去噪;
                    discreteDenoisingDistNumericUpDown.Text = imageSet.分段距离.ToString();
                    discreteDenoisingCountNumericUpDown.Text = imageSet.成段点数.ToString();

                    isUseAngleOptCheck.IsChecked = imageSet.isUseAngleOpt;

                    ShowCorrectionRatios(imageSet);

                    useBaseLineDetCheck.IsChecked = imageSet.isUseBaseLine;
                    useHalfGlueWidthCheck.IsChecked = imageSet.isUseHalfGlueWidth;
                    glueWidthSideComboBox.SelectedIndex = imageSet.glueWidthSide == 2 ? 1 : 0;
                    IgnoreHighNumericUpDown.Text = imageSet.distBaseLineThre.ToString();
                    baseLineRangeLowerNumericUpDown.Text = imageSet.distBaseLineRangeLower.ToString();
                    baseLineRangeUpperNumericUpDown.Text = imageSet.distBaseLineRangeUpper.ToString();

                    // 切换图像参数时同步加载气泡检测设置。
                    useBubbleDetCheck.IsChecked = imageSet.isUseBubbleDet;
                    bubblePointMinDistanceNumericUpDown.Text = imageSet.bubblePointMinDistance.ToString();



                        




                    LoadUpData();
                    imageSetGrid.IsEnabled = true;
                    this.imageSet = imageSet;
                    UpdateRoiSizeLabels();
                    showPara = true;
                    glueLenthGrid.IsEnabled = true;
                }
                catch (Exception ex)
                {
                    System.Windows.Forms.MessageBox.Show(ex.ToString());
                }


                //机器人姿态更新


            }

            if (!existImage)
            {
                if (showImageComboBox.SelectedIndex != TrajectoryPositionView)
                    hWindowModel.Clear();
                hImage = null;
            }
            if (!showPara)
            {
                imageSetGrid.IsEnabled = false;
                glueLenthGrid.IsEnabled = false;

                imageSet = null;
            }

            UpdateImageAlignmentStatus();
            //刷新界面
            int showImageComboboxIndex = showImageComboBox.SelectedIndex;

            if (showImageComboboxIndex == GlueDetectionResultView && IsFusionInspectionActive)
            {
                UpdateFusionView(LaserSectionFusion.EvaluationMode.Inspection);
                return;
            }
            UpdateFusionPreview(showImageComboboxIndex == LaserSectionView);
            if (showImageComboboxIndex == LaserSectionView) return;

            if (showImageComboboxIndex == 0)
            {
                // 原图切图直接刷新，保留两个显示框复选框的状态。
                ShowOriginalImage();
            }
            else if (showImageComboboxIndex == 2)
            {
                showImageComboBox.SelectedIndex = -1;
                showImageComboBox.SelectedIndex = 0;
            }
            else if (showImageComboboxIndex == TrajectoryPositionView)
            {
                // 图上点选在列表事件结束后统一移动黄点，避免重复刷新或重置显示方式。
                if (!selectingTrajectoryPoint)
                    ShowTrajectoryLocation();
            }
            else
            {
                showImageComboBox.SelectedIndex = -1;
                switch (showImageComboboxIndex)
                {
                    case 1:
                        runOutLineButton_Click(null, null);
                        break;
                    case 3:
                        runButton_Click2(null, null);
                        break;

                }
                showImageComboBox.SelectedIndex = showImageComboboxIndex;
            }



        }


        /// <summary>
        /// 打开当前检测段、当前选中相机的图片参数移动弹窗，并在二次确认通过后执行整批移动。
        /// 不要求加载采集图像；运行自动测试或范围矫正时拒绝操作，完成后保留未保存状态。
        /// </summary>
        /// <param name="sender">触发事件的图片参数移动按钮，不读取其状态。</param>
        /// <param name="e">WPF 点击事件参数，不修改事件处理标记。</param>
        /// <remarks>必须在 UI 线程调用；异常在事件边界显示给用户，不自动写入车型配置。</remarks>
        private void moveImageParametersButton_Click(object sender, RoutedEventArgs e)
        {
            if (isCorrectingRange || isAuto)
            {
                System.Windows.MessageBox.Show(this, "请先停止自动测试或等待范围矫正结束，再移动图片参数。", "图片参数移动");
                return;
            }
            int cutIndex = cutSetListBox.SelectedIndex;
            int cameraIndex = selectCamListBox.SelectedIndex;
            if (set == null || cutIndex < 0 || cutIndex >= set.CutSets.Count
                || cameraIndex < 0 || set.CutSets[cutIndex] == null)
            {
                System.Windows.MessageBox.Show(this, "请先选择车型、检测段和相机。", "图片参数移动");
                return;
            }
            CutSet currentCut = set.CutSets[cutIndex];
            if (currentCut.ImageNum <= 0 || currentCut.imageSet == null || cameraIndex >= currentCut.imageSet.Count
                || currentCut.imageSet[cameraIndex] == null || currentCut.imageSet[cameraIndex].Count < currentCut.ImageNum)
            {
                System.Windows.MessageBox.Show(this, "当前相机的图片参数数量不足，请先检查检测段的图片数量配置。", "图片参数移动");
                return;
            }
            string scope = $"车型：{set.Name}\n检测段：{currentCut.Name}，相机：Cam{cameraIndex + 1}";
            var moveWindow = new WindowMoveImageParameters(selectPictureListBox.SelectedIndex, currentCut.ImageNum, scope)
            {
                Owner = this
            };
            if (moveWindow.ShowDialog() != true)
                return;
            try
            {
                ApplyImageParameterMove(currentCut.imageSet[cameraIndex], currentCut.ImageNum,
                    moveWindow.StartId, moveWindow.EndId, moveWindow.TargetStartId);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(this, "图片参数移动未完成：" + ex.Message, "图片参数移动",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            System.Windows.MessageBox.Show(this, "图片参数移动完成，请点击“保存参数”保存修改。", "图片参数移动");
        }

        /// <summary>
        /// 保存当前图片尚未写回的拖动框，执行指定相机的参数移动，并清除旧引用及检测结果后刷新当前图片。
        /// 保持图片选择及显示框勾选状态；刷新前断开旧参数引用，避免旧检测框写回刚移动的参数。
        /// 移入融合段的新基准线继承当前相机选择，并清除其他相机在对应目标位置的启用标记。
        /// </summary>
        /// <param name="frames">当前检测段、当前选中相机的参数列表，不允许为空且须包含 imageCount 个参数。</param>
        /// <param name="imageCount">当前检测段配置的图片数量，大于 0；超出数量的历史参数保持原样。</param>
        /// <param name="startId">源区间起始图片 ID，必须在 0 至 endId 之间。</param>
        /// <param name="endId">源区间结束图片 ID，包含此位置，必须小于 imageCount。</param>
        /// <param name="targetStartId">目标起始图片 ID，目标完整区间必须位于有效图片范围内。</param>
        /// <exception cref="ArgumentException">参数列表为空，区间倒置或源、目标区间越界。</exception>
        /// <exception cref="InvalidOperationException">列表数量不足或源参数为空，准备阶段终止移动。</exception>
        /// <remarks>
        /// 仅在 UI 线程且没有自动测试或范围矫正任务时调用，不写配置文件。
        /// 移动提交后即标记未保存；显示刷新失败时单独提示，保留已提交结果供用户保存。
        /// </remarks>
        private void ApplyImageParameterMove(List<ImageSet> frames, int imageCount, int startId, int endId, int targetStartId)
        {
            int targetEndId = ImageParameterMover.GetTargetEndId(imageCount, startId, endId, targetStartId);
            if (startId == targetStartId)
                return;
            SaveOriginalImageRegions(true);
            ImageParameterMover.Move(frames, imageCount, startId, endId, targetStartId);
            if (cutSet?.UseLaserSectionFusion == true)
            {
                int camera = selectCamListBox.SelectedIndex;
                for (int parameter = targetStartId; parameter <= targetEndId; parameter++)
                    if (frames[parameter].isUseBaseLine) LaserSectionFusion.SelectBaseLine(cutSet, parameter, camera);
            }
            isAlter = true;
            // 当前字段和拖动快照可能仍指向移动前的对象，刷新入口会先保存它们，因此必须先断开引用。
            imageSet = null;
            baseLineDragFrame = null;
            baseLineDragRegions = null;
            resultData = new Data();
            bResult = new BResult();
            try
            {
                SelectedCamAndImage();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(this, "参数已移动，但当前图片刷新失败：" + ex.Message
                    + "\n请重新选择图片并保存参数。", "图片参数移动", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void saveParametersButton_Click(object sender, RoutedEventArgs e)
        {
            if (isCorrectingRange)
                return;
            if (set == null || carTypeComboBox.SelectedIndex < 0)
            {
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheVehicleModelFirst);
                return;
            }
            try
            {
                SaveOriginalImageRegions(true);
                UpData(null, EventArgs.Empty);
                if (imageSet != null)
                    updateBaseLineRegion();
                if (!set.Save())
                {
                    isAlter = true;
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.SaveFailed + set.ErrMsg,
                        _3DLaserGlueInspection.Resources.LanguageDict.Prompt,
                        System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
                    return;
                }
                isAlter = false;
                System.Windows.Forms.MessageBox.Show(string.Format(
                    _3DLaserGlueInspection.Resources.LanguageDict.VisionParametersSaved, set.Name));
            }
            catch (Exception ex)
            {
                isAlter = true;
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.SaveFailed + ex.Message);
            }
        }

        /// <summary>切换车型并加载其参数，回填图片保存及每日清理时间，重新计算已加载图片与新车型参数的临时对应关系。</summary>
        /// <param name="sender">车型选择控件，不读取其实例。</param>
        /// <param name="e">选择变化事件，不修改事件标记。</param>
        /// <remarks>UI 线程调用；沿用既有未保存参数提示及车型资源释放流程。</remarks>
        private void carTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isAlter && set != null)
            {
                DialogResult dialogResult = System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.DoYouWantToSaveIt + " " + set.Name + " " + _3DLaserGlueInspection.Resources.LanguageDict.Para, _3DLaserGlueInspection.Resources.LanguageDict.Prompt, System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Warning);
                if (dialogResult == System.Windows.Forms.DialogResult.Yes)
                {
                    if (!set.Save())
                    {
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.SaveFailed + set.ErrMsg, _3DLaserGlueInspection.Resources.LanguageDict.Prompt, System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
                        //改回原来的
                        carTypeComboBox.SelectionChanged -= new SelectionChangedEventHandler(carTypeComboBox_SelectionChanged);
                        carTypeComboBox.Text = set.Name;
                        carTypeComboBox.SelectionChanged += new SelectionChangedEventHandler(carTypeComboBox_SelectionChanged);
                        return;
                    }
                }
                isAlter = false;
            }

            imageParameterOffsets.Clear();
            imageAlignmentMessages.Clear();
            CamParamName = null;
            if (carTypeComboBox.SelectedIndex >= 0)
            {
                foreach (var item in car.Cars.Values)
                {
                    if (item.Name == carTypeComboBox.Items[carTypeComboBox.SelectedIndex].ToString())
                    {
                        CamParamName = item.CamParamName;
                        break;
                    }
                }

                



                set?.Dispose();
                set = new Setting(carTypeComboBox.Items[carTypeComboBox.SelectedIndex].ToString());
                set.Load();
                cutSetListBox.Items.Clear();
                for (int i = 0; i < set.CutSets.Count; i++)
                {
                    cutSetListBox.Items.Add(set.CutSets[i].Name);
                }

                UnLoadUpDataSet();
                saveNGImageCheck.IsChecked = set.OtherSet.SaveNGImage;
                saveOKImageCheck.IsChecked = set.OtherSet.SaveOKImage;
                saveImageDirTextBox.Text = set.OtherSet.SaveImagePath;
                imageCleanupHourComboBox.ItemsSource = Enumerable.Range(0, 24).Select(value => value.ToString("00")).ToArray();
                imageCleanupMinuteComboBox.ItemsSource = Enumerable.Range(0, 60).Select(value => value.ToString("00")).ToArray();
                imageCleanupHourComboBox.SelectedIndex = set.OtherSet.ImageCleanupHour >= 0 && set.OtherSet.ImageCleanupHour < 24 ? set.OtherSet.ImageCleanupHour : 18;
                imageCleanupMinuteComboBox.SelectedIndex = set.OtherSet.ImageCleanupMinute >= 0 && set.OtherSet.ImageCleanupMinute < 60 ? set.OtherSet.ImageCleanupMinute : 30;
                LoadUpDataSet();

                addButton.IsEnabled = deleteButton.IsEnabled = true;
            }
            else
            {
                set = null;
                addButton.IsEnabled = deleteButton.IsEnabled = false;
            }
            RebuildImageParameterAlignment();
            RefreshParameterImageList();
            SelectedCamAndImage();
        }

        /// <summary>切换当前检测段，按相机组刷新相机选择项，并回填显示、融合、胶长和图片位置等段参数。</summary>
        /// <param name="sender">检测段列表，不读取其事件发送实例。</param>
        /// <param name="e">检测段选择变化事件，不修改事件标记。</param>
        /// <remarks>在 UI 线程调用；回填段参数时暂停写回订阅，避免覆盖新选中段的配置。</remarks>
        private void cutSetListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            selectPictureListBox.SelectedIndex = -1;
            if (cutSetListBox.SelectedIndex >= 0)
            {
                //根据camparas来判断要显示多少个相机
                Params.Param.TryGetValue(CamParamName, out var camParams);


                System.Windows.Controls.CheckBox[] camCheckBoxes = new System.Windows.Controls.CheckBox[] { enableCam1Check, enableCam2Check, enableCam3Check, enableCam4Check };
                for (int i = 0; i < camCheckBoxes.Length; i++)
                {
                    camCheckBoxes[i].Visibility = Visibility.Hidden;
                }
                selectCamListBox.Items.Clear();
                for (int i = 0; i < camParams.Count; i++)
                {
                    selectCamListBox.Items.Add(_3DLaserGlueInspection.Resources.LanguageDict.Cam1 + (i + 1).ToString());

                    camCheckBoxes[i].Visibility = Visibility.Visible;
                }
                


                cutSet = set.CutSets[cutSetListBox.SelectedIndex];
                if (cutSet != null)
                {
                    UnLoadUpData();
                    LoadFusionSettings(cutSet);

                    enableCam1Check.IsChecked = cutSet.CamEnabled[0];
                    enableCam2Check.IsChecked = cutSet.CamEnabled[1];
                    enableCam3Check.IsChecked = cutSet.CamEnabled[2];
                    enableCam4Check.IsChecked = cutSet.CamEnabled[3];

                    //isUseAngleOptCheck.IsChecked = cutSet.isUseAngleOpt;
                    coefficientSharingCheck.IsChecked = cutSet.isCoefficientSharing;

                    imageCountNumericUpDown.Text = cutSet.ImageNum.ToString();

                    showWidthNumericUpDown.Text = cutSet.ShowWidth.ToString();
                    showHeightNumericUpDown.Text = cutSet.ShowHeight.ToString();
                    showOffsetXTextBox.Text = cutSet.ShowOffsetX.ToString("R", CultureInfo.CurrentCulture);
                    showOffsetYTextBox.Text = cutSet.ShowOffsetY.ToString("R", CultureInfo.CurrentCulture);
                    colorLimitMaxNumericUpDown.Text = cutSet.ShowColorMax.ToString();
                    colorLimitMinNumericUpDown.Text = cutSet.ShowColorMin.ToString();
                    identificationSizeNumericUpDown.Text = cutSet.Size.ToString();
                    startImageIndexNumericUpDown.Text = cutSet.StartImageIndex.ToString();
                    endImageIndexNumericUpDown.Text = cutSet.EndImageIndex.ToString();
                    scaleSizeNumericUpDown.Text = cutSet.scaleSize.ToString();

                    // 胶长检测
                    glueWidthThreNumericUpDown.Text = cutSet.glueWidthThre.ToString();
                    glueLenthMinNumericUpDown.Text = cutSet.glueLenthMin.ToString();
                    glueLenthMaxNumericUpDown.Text = cutSet.glueLenthMax.ToString();
                    glueLenthStartDetIDNumericUpDown.Text = cutSet.glueStartID.ToString();
                    glueLenthEndDetIDNumericUpDown.Text = cutSet.glueEndID.ToString();
                    useOverlappingAdhesiveLehgthDetecctCheck.IsChecked = cutSet.glueLenthDetEnable;
                    consecutiveNGCountNumericUpDown.Text = cutSet.consecutiveNGCount.ToString();

                    //SelectedCamAndImage();

                    LoadUpData();

                    camUsedGroupBox.IsEnabled = publicParaGridBox.IsEnabled = true;
                    return;
                }
            }
            cutSet = null;
            camUsedGroupBox.IsEnabled = publicParaGridBox.IsEnabled = false;

            ////更新机器人姿态

            //Robot3DPoseDict.Clear();
            //List<string> camKeyList = new List<string> { "Cam1", "Cam2", "Cam3", "Cam4" };

            ////数据初始化
            //foreach (var camKey in camKeyList)
            //{
            //    var dictRobotPoseList = new SynchronizedList<Dictionary<long, PoseParameters>>();
            //    Robot3DPoseDict.Add(camKey, dictRobotPoseList);
            //    for (int indexTaskCut = 0; indexTaskCut < Images.Count; indexTaskCut++)
            //    {
            //        var dictRobotPose = new Dictionary<long, PoseParameters>();
            //        Robot3DPoseDict[camKey].Add(dictRobotPose);

            //    }
            //}



        }

        void numericUpDownImageNumUpData(object sender, EventArgs e)
        {
            if (cutSetListBox.SelectedIndex >= 0)
            {
                var cutSet = set.CutSets[cutSetListBox.SelectedIndex];
                if (cutSet != null)
                {
                    isAlter = true;
                    cutSet.ImageNum = Convert.ToInt32(imageCountNumericUpDown.Text);
                    for (int i = 0; i < 4; i++)
                    {
                        while (cutSet.imageSet.Count <= i)
                        {
                            cutSet.imageSet.Add(new List<ImageSet>());
                        }
                        while (cutSet.imageSet[i].Count < cutSet.ImageNum)
                        {
                            cutSet.imageSet[i].Add(new ImageSet(cutSet.imageSet[i].Count));
                        }
                    }
                }
            }
        }

        private void addButton_Click(object sender, RoutedEventArgs e)
        {
            WindowGetName form = new WindowGetName();
            form.CheckName = new string[set.CutSets.Count];
            for (int i = 0; i < set.CutSets.Count; i++)
            {
                form.CheckName[i] = set.CutSets[i].Name;
            }
            if ((bool)form.ShowDialog())
            {
                CutSet cutSet = new CutSet(form.Value);
                cutSet.AfterDeserialize();

                XLDData xLDData = new XLDData(form.Value);
                if (!string.IsNullOrEmpty(form.CopyName))
                {
                    foreach (var c in set.CutSets)
                    {
                        if (c.Name == form.CopyName)
                        {
                            cutSet = c.Clone();
                            cutSet.Name = form.Value;
                            break;
                        }
                    }
                    foreach (var x in set.XLDDatas)
                    {
                        if (x.Name == form.CopyName)
                        {
                            xLDData = x.Clone();
                            xLDData.Name = form.Value;
                            break;
                        }
                    }
                }
                set.CutSets.Add(cutSet);
                set.XLDDatas.Add(xLDData);
                cutSetListBox.Items.Add(form.Value);

                isAlter = true;
            }
        }

        private void deleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (cutSetListBox.SelectedIndex >= 0)
            {
                set.CutSets.RemoveAt(cutSetListBox.SelectedIndex);
                set.XLDDatas.RemoveAt(cutSetListBox.SelectedIndex);
                cutSetListBox.Items.RemoveAt(cutSetListBox.SelectedIndex);

                isAlter = true;
            }
        }

        /// <summary>
        /// 在设置界面已选好作业、检测段、相机和图片时，使用 Ctrl+D 切换下一张、Ctrl+A 切换上一张。
        /// 通过修改图片列表选中项复用现有的参数保存、图片加载和显示刷新流程，并将目标项滚动到可见区域；
        /// 到达首尾时保持当前图片，不循环切换，也不跨检测段或相机。
        /// </summary>
        /// <param name="sender">触发预览键盘事件的设置窗口；本方法不修改此参数。</param>
        /// <param name="e">当前键盘事件，用于读取按键并标记已处理；由 WPF 事件系统提供，不允许为空。</param>
        /// <remarks>
        /// 仅在窗口 UI 线程执行；自动检测、批量矫正或图片列表禁用期间不切换图片。
        /// 仅匹配单独的 Ctrl 修饰键；条件齐备时在预览阶段处理事件，使子控件获得焦点时快捷键仍有效，
        /// 并阻止 Ctrl+A 继续触发子控件的全选行为。未选齐时保留控件原有键盘行为。
        /// 本方法不分配或释放图片资源，图片切换产生的参数和显示更新由原有选中项变更事件负责。
        /// </remarks>
        private void WindowVision_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Handled || Keyboard.Modifiers != ModifierKeys.Control || (e.Key != Key.D && e.Key != Key.A))
                return;

            if (isAuto || isCorrectingRange || !visionSettingsGrid.IsEnabled || !selectPictureListBox.IsEnabled
                || set == null || cutSet == null || carTypeComboBox.SelectedIndex < 0
                || cutSetListBox.SelectedIndex < 0 || selectCamListBox.SelectedIndex < 0
                || selectPictureListBox.SelectedIndex < 0)
                return;

            // 即使已到首尾也消费快捷键，避免 Ctrl+A 在列表或参数输入框中继续执行全选。
            e.Handled = true;
            int nextIndex = selectPictureListBox.SelectedIndex + (e.Key == Key.D ? 1 : -1);
            if (nextIndex < 0 || nextIndex >= selectPictureListBox.Items.Count)
                return;

            selectPictureListBox.SelectedIndex = nextIndex;
            selectPictureListBox.ScrollIntoView(selectPictureListBox.SelectedItem);
        }

        /// <summary>切换相机后刷新参数双列列表，再按该相机映射加载图片。</summary>
        /// <param name="sender">相机选择控件，不读取其实例。</param>
        /// <param name="e">选择变化事件，不修改事件标记。</param>
        /// <remarks>仅在 UI 线程运行，参数修改仍绑定原有 ImageSet 对象。</remarks>
        private void selectCamListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshParameterImageList();
            SelectedCamAndImage();

        }

        private void selectPictureListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SelectedCamAndImage();
        }

        private void openDirButton_Click(object sender, RoutedEventArgs e)
        {
            FolderBrowserDialog folder = new FolderBrowserDialog();
            folder.SelectedPath = "D:\\image\\";
            DateTime dateTime = DateTime.Now;
            if (carTypeComboBox.SelectedIndex >= 0 && set != null)
            {
                folder.SelectedPath = set.OtherSet.SaveImagePath + "\\" + carTypeComboBox.Items[carTypeComboBox.SelectedIndex].ToString() + "\\" + $"{dateTime:yyyy-MM-dd}";
            }
            if (folder.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                string[] dataSources = Directory.GetDirectories(folder.SelectedPath);
                dataScoreComboBox.Items.Clear();
                //dataScoreComboBox.Items.AddRange(strings);
                for (int i = 0; i < dataSources.Length; i++)
                {
                    dataScoreComboBox.Items.Add(dataSources[i]);
                }
                dataScoreComboBox.SelectedIndex = 0;
            }
        }

        /// <summary>加载本批原图和机器人记录，清除旧数据结果并按车型起点自动建立临时对应关系。</summary>
        /// <param name="sender">数据源选择控件，不读取其实例。</param>
        /// <param name="e">选择变化事件，不修改事件标记。</param>
        /// <remarks>在 UI 线程替换图像资源；无起点基准时使用相同 ID，不修改参数内容和保存状态。</remarks>
        private void dataScoreComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SaveOriginalImageRegions(true);
            imageParameterOffsets.Clear();
            imageAlignmentMessages.Clear();
            hImage = null;
            currentRobotPose = lastRobotPose = null;
            hWindowModel.Clear();
            // 无论是否选中了新的数据源，都不能沿用上一次数据源的姿态格式状态。
            recordedRobotPoseHasR7 = null;

            //数据清空
            robotPoseKeys.Clear();
            robotPoseValues.Clear();
            ImageKeys.Clear();

            Robot3DPoseDict.Clear();

            CamCenter3DPoseDict.Clear();
            Point3DXsDict.Clear();
            Point3DYsDict.Clear();
            Point3DZsDict.Clear();

            foreach (var item in Images)
            {
                foreach (var item2 in item.Values)
                {
                    foreach (var item3 in item2.Values)
                    {
                        item3?.Dispose();
                    }
                }
            }
            Images.Clear();

            RefreshParameterImageList();
            UpdateImageAlignmentStatus();
            if (dataScoreComboBox.SelectedIndex >= 0)
            {
                string basePath = dataScoreComboBox.Items[dataScoreComboBox.SelectedIndex].ToString();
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
                                robotPoseKeys = paramList;
                            }
                            else
                            {
                                System.Windows.Forms.MessageBox.Show(robotPoseKeysPath + _3DLaserGlueInspection.Resources.LanguageDict.FileFormatException);
                                return;
                            }
                        }
                    }
                    else
                    {
                        System.Windows.Forms.MessageBox.Show(robotPoseKeysPath + _3DLaserGlueInspection.Resources.LanguageDict.FileDoesNotExist);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    System.Windows.Forms.MessageBox.Show(ex.ToString());
                    return;
                }
                try
                {
                    // 切换数据源时先清除格式状态，只有完整解析成功后才写入新状态。
                    recordedRobotPoseHasR7 = null;
                    string robotPoseValuesPath = $"{basePath}\\robotPoseValues.xml";
                    if (File.Exists(robotPoseValuesPath))
                    {
                        XmlSerializer xml = new XmlSerializer(typeof(SynchronizedList<double[]>));
                        using (FileStream stream = new FileStream(robotPoseValuesPath, FileMode.OpenOrCreate))
                        {
                            var paramList = (SynchronizedList<double[]>)xml.Deserialize(stream);
                            if (paramList != null)
                            {
                                // 数据源可以来自不同车型，姿态字段必须按当前相机类型读取。
                                if (!TryGetCurrentCameraHandEyeType(out CameraHandEyeType dataHandEyeType))
                                {
                                    return;
                                }
                                bool dataHasR7 = dataHandEyeType == CameraHandEyeType.SevenAxis;
                                if (!TryValidateRecordedRobotPoseFormat(
                                    paramList, dataHasR7, out string formatError))
                                {
                                    System.Windows.Forms.MessageBox.Show(robotPoseValuesPath + ": " + formatError);
                                    return;
                                }

                                // 先解析到临时列表，避免中途遇到坏数据时留下半套姿态。
                                List<PoseParameters> parsedRobotPoses = new List<PoseParameters>();
                                foreach (var pose in paramList)
                                {
                                    if (!SevenAxisRobotSupport.TryReadRecordedPose(
                                        pose, dataHasR7,
                                        out PoseParameters posePara, out string poseError))
                                    {
                                        System.Windows.Forms.MessageBox.Show(robotPoseValuesPath + ": " + poseError);
                                        return;
                                    }
                                    parsedRobotPoses.Add(posePara);
                                }

                                if (robotPoseKeys.Count != parsedRobotPoses.Count)
                                {
                                    System.Windows.Forms.MessageBox.Show(
                                        robotPoseValuesPath + ": robot pose keys and values have different lengths.");
                                    return;
                                }

                                robotPoseValues.Clear();
                                foreach (PoseParameters posePara in parsedRobotPoses)
                                {
                                    robotPoseValues.Add(posePara);
                                }
                                recordedRobotPoseHasR7 = dataHasR7;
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
                        System.Windows.Forms.MessageBox.Show(robotPoseValuesPath + _3DLaserGlueInspection.Resources.LanguageDict.FileDoesNotExist);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    System.Windows.Forms.MessageBox.Show(ex.ToString());
                    return;
                }
                try
                {
                    string[] 段数 = Directory.GetDirectories(basePath);
                    for (int i = 0; i < 段数.Length; i++)
                    {
                        if (int.TryParse(System.IO.Path.GetFileNameWithoutExtension(段数[i]), out int i段数))
                        {
                            while (ImageKeys.Count <= i段数) { ImageKeys.Add(new Dictionary<string, SynchronizedList<long>>()); }
                            while (Images.Count <= i段数) { Images.Add(new Dictionary<string, Dictionary<long, Mat>>()); }
                            string[] 相机名 = Directory.GetDirectories(段数[i]);
                            for (int j = 0; j < 相机名.Length; j++)
                            {
                                string camKey = System.IO.Path.GetFileNameWithoutExtension(相机名[j]);
                                var imageDict = new Dictionary<long, Mat>();
                                Images[i段数].Add(camKey, imageDict);
                                string[] imagesPath = Directory.GetFiles(相机名[j], "*.png");
                                for (int k = 0; k < imagesPath.Length; k++)
                                {
                                    if (long.TryParse(System.IO.Path.GetFileNameWithoutExtension(imagesPath[k]), out long imageKey))
                                    {
                                        Mat hImage = null;
                                        try
                                        {
                                            hImage = new Mat(imagesPath[k], ImreadModes.Unchanged);
                                        }
                                        catch (Exception ex)
                                        {

                                        }
                                        if (hImage != null)
                                        {
                                            imageDict.Add(imageKey, hImage);
                                        }
                                        else
                                        {
                                            System.Windows.Forms.MessageBox.Show(imagesPath[k] + _3DLaserGlueInspection.Resources.LanguageDict.FileDoesNotExist);
                                        }
                                    }
                                }
                                var keyList = new SynchronizedList<long>(imageDict.Keys.OrderBy(key => key).ToList());
                                ImageKeys[i段数].Add(camKey, keyList);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Windows.Forms.MessageBox.Show(ex.ToString());
                    return;
                }
            }
            RebuildImageParameterAlignment();
            RefreshParameterImageList();
            SelectedCamAndImage();
        }

        private void lastSourecButton_Click(object sender, RoutedEventArgs e)
        {
            if (dataScoreComboBox.Items.Count < 1)
            {
                return;
            }
            if (dataScoreComboBox.SelectedIndex <= 0)
            {
                dataScoreComboBox.SelectedIndex = dataScoreComboBox.Items.Count - 1;
            }
            else
            {
                dataScoreComboBox.SelectedIndex -= 1;
            }
            currentSourceIDLabel.Content = dataScoreComboBox.SelectedIndex.ToString();

        }

        private void nextSourecButton_Click(object sender, RoutedEventArgs e)
        {
            if (dataScoreComboBox.Items.Count < 1)
            {
                return;
            }
            if (dataScoreComboBox.SelectedIndex >= dataScoreComboBox.Items.Count - 1)
            {
                dataScoreComboBox.SelectedIndex = 0;
            }
            else
            {
                dataScoreComboBox.SelectedIndex += 1;
            }
            currentSourceIDLabel.Content = dataScoreComboBox.SelectedIndex.ToString();
        }

        /// <summary>保存当前原图的裁剪框、蓝色涂胶框及基准框，并记录基准框拖动后的示教尺寸。</summary>
        /// <param name="updateControls">是否将原裁剪框的新位置同步回数值控件，默认不回填。</param>
        /// <remarks>仅在 UI 线程、切换当前图像引用前调用；蓝框由当前 imageSet 持有，不按已变化的列表索引写回。</remarks>
        private void SaveOriginalImageRegions(bool updateControls = false)
        {
            SaveRoiRegion(updateControls);
            SaveGlueRoiRegion();
            updateBaseLineRegion();

            try
            {
                if (imageSet != null && hImage != null && !hImage.Empty()
                    && ReferenceEquals(baseLineDragFrame, imageSet) && baseLineDragRegions != null)
                {
                    RectData[] current = { imageSet.baseLineRegion1, imageSet.baseLineRegion2 };
                    for (int i = 0; i < current.Length; i++)
                    {
                        RectData before = baseLineDragRegions[i], after = current[i];
                        if (before != null && after != null && (before.X != after.X || before.Y != after.Y
                            || before.Width != after.Width || before.Height != after.Height || before.Angle != after.Angle))
                        {
                            imageSet.baseLineImageWidth = hImage.Cols;
                            imageSet.baseLineImageHeight = hImage.Rows;
                            isAlter = true;
                        }
                    }
                }
                baseLineDragFrame = null;
                baseLineDragRegions = null;
            }
            catch (Exception ex)
            {
            }
          
        }

        /// <summary>读取裁剪输入框。控件仍显示原值的三位小数时直接使用原值，避免修改其他参数时截断裁剪精度。</summary>
        /// <param name="text">裁剪坐标输入框的文本，使用当前界面区域格式。</param>
        /// <param name="value">配方中保存的未舍入归一化坐标。</param>
        /// <returns>原始值或用户新输入的坐标。</returns>
        /// <exception cref="FormatException">用户输入无法转换为数值，由参数写回流程处理。</exception>
        private static double ReadCropBound(string text, double value)
        {
            return text == value.ToString("F3") ? value : Convert.ToDouble(text);
        }

        /// <summary>统一以三位小数回显横向和纵向裁剪范围，回填期间暂停参数写回事件。</summary>
        /// <param name="frame">当前要显示的图片参数，四个裁剪边界以原图归一化坐标存储。</param>
        /// <remarks>在 UI 线程调用；只修改文本显示，并恢复调用前的写回状态。</remarks>
        private void ShowCropBounds(ImageSet frame)
        {
            bool wasUpdating = isUpdatingRoiControls;
            isUpdatingRoiControls = true;
            try
            {
                leftRangeMinNumericUpDown.Text = frame.LeftX.ToString("F3");
                leftRangeMaxNumericUpDown.Text = frame.RightX.ToString("F3");
                topRangeMinNumericUpDown.Text = frame.TopY.ToString("F3");
                topRangeMaxNumericUpDown.Text = frame.DownY.ToString("F3");
            }
            finally { isUpdatingRoiControls = wasUpdating; }
        }

        /// <summary>离开裁剪输入框时，以三位小数回显当前已接收的坐标。</summary>
        /// <param name="sender">失去焦点的裁剪输入框。</param>
        /// <param name="e">失去焦点事件，按只读使用。</param>
        /// <remarks>在 UI 线程调用。参数由现有编辑事件接收，这里只刷新显示。</remarks>
        private void CropRange_LostFocus(object sender, RoutedEventArgs e)
        {
            if (imageSet != null) ShowCropBounds(imageSet);
        }

        /// <summary>把原图裁剪框的像素边界保存为当前帧的归一化坐标，必要时刷新三位小数的回显及尺寸。</summary>
        /// <param name="updateControls">为 true 时回填坐标框和物理尺寸标签。</param>
        /// <remarks>在 UI 线程借用当前原图和裁剪框；框无效时保留上次有效坐标。</remarks>
        private void SaveRoiRegion(bool updateControls)
        {
            try
            {
                if (imageSet == null || hImage == null || hImage.IsDisposed || hImage.Empty() || !hWindowModel.RectExists("detRect")) return;
                RectData rect = hWindowModel.GetRectData("detRect");
                double left = Math.Max(0, Math.Min(1, rect.X / hImage.Cols));
                double right = Math.Max(0, Math.Min(1, (rect.X + rect.Width) / hImage.Cols));
                double top = Math.Max(0, Math.Min(1, rect.Y / hImage.Rows));
                double bottom = Math.Max(0, Math.Min(1, (rect.Y + rect.Height) / hImage.Rows));
                if (!(right > left) || !(bottom > top)) return;
                if (Math.Abs(imageSet.LeftX - left) > 1e-12 || Math.Abs(imageSet.RightX - right) > 1e-12
                    || Math.Abs(imageSet.TopY - top) > 1e-12 || Math.Abs(imageSet.DownY - bottom) > 1e-12)
                {
                    isAlter = true;
                    imageSet.LeftX = left;
                    imageSet.RightX = right;
                    imageSet.TopY = top;
                    imageSet.DownY = bottom;
                }
                if (updateControls)
                {
                    ShowCropBounds(imageSet);
                    UpdateRoiSizeLabels();
                }
                
            }
            catch (Exception ex)
            {
                

            }
            
        }

        private void UpdateRoiSizeLabels()
        {
            if (hImage == null || hImage.IsDisposed || hImage.Empty() || imageSet == null || cutSet == null || CamParamName == null || camKey == null) return;
            if (Params.CamPar.TryGetValue(CamParamName, out var hCamPars) && hCamPars.TryGetValue(camKey, out var hCamPar)
                && Params.LightInCam.TryGetValue(CamParamName, out var lightInCams) && lightInCams.TryGetValue(camKey, out var lightInCam))
            {
                using (Mat imagePoint = Mat.Zeros(2, 2, MatType.CV_64FC1))
                {
                    imagePoint.At<double>(0, 0) = imageSet.LeftX * hImage.Width;
                    imagePoint.At<double>(0, 1) = imageSet.TopY * hImage.Height;
                    imagePoint.At<double>(1, 0) = imageSet.RightX * hImage.Width;
                    imagePoint.At<double>(1, 1) = imageSet.DownY * hImage.Height;
                    Vision.GetXY(hCamPar, lightInCam, imagePoint, out Mat lightXY);
                    using (lightXY)
                    {
                        Vision.scalePoint(lightXY, cutSet, 90 - lightInCam.rx, out Mat scaled);
                        using (scaled)
                        {
                            roiHeightLabel.Content = ((scaled.At<double>(1, 1) - scaled.At<double>(0, 1)) / cutSet.scaleSize).ToString("F2") + "mm";
                            roiWidthLabel.Content = ((scaled.At<double>(1, 0) - scaled.At<double>(0, 0)) / cutSet.scaleSize).ToString("F2") + "mm";
                        }
                    }
                }
            }
        }

        private void RefreshRoiRegion()
        {
            hWindowModel.RemoveRect("detRect");
            if (showRangeCheck.IsChecked == true && showImageComboBox.SelectedIndex == 0
                && imageSet != null && hImage != null && !hImage.Empty())
            {
                // 数字输入过程中可能暂时出现上下限倒置，不绘制无效矩形。
                if (!(imageSet.RightX > imageSet.LeftX) || !(imageSet.DownY > imageSet.TopY)
                    || !SizeCorrectionMatrix.IsFinite(imageSet.LeftX) || !SizeCorrectionMatrix.IsFinite(imageSet.RightX)
                    || !SizeCorrectionMatrix.IsFinite(imageSet.TopY) || !SizeCorrectionMatrix.IsFinite(imageSet.DownY)) return;
                hWindowModel.AddRect("detRect", imageSet.LeftX * hImage.Cols, imageSet.TopY * hImage.Rows,
                    (imageSet.RightX - imageSet.LeftX) * hImage.Cols, (imageSet.DownY - imageSet.TopY) * hImage.Rows, true, Colors.Red);
            }
        }

        /// <summary>显示当前仿真原图，绑定这张图对应的相机标定，并按各自开关恢复裁剪框、涂胶框和基准框。</summary>
        /// <remarks>仅在 UI 线程调用；图像由 Images 集合持有，本方法不释放或修改图像。</remarks>
        private void ShowOriginalImage()
        {
            if (hImage == null || hImage.IsDisposed || hImage.Empty()) return;
            string calibrationGroup = CamParamName;
            string cameraKey = camKey;
            hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(hImage).Clone());
            // 保存位图所属的相机，避免选图失败时使用新选中的相机标定计算旧图。
            hWindowModel.GetPixelInfoSuffix = point => GetSimulationImagePointInfo(point, calibrationGroup, cameraKey);
            RefreshRoiRegion();
            RefreshCorrectionBaseLineRegions();
            RefreshGlueRoiRegion();
        }

        /// <summary>
        /// 为仿真图像的点击像素读取对应相机标定并计算涂胶中心坐标系的 Z 值。
        /// 图像坐标先加上相机采集偏移，以匹配标定使用的整幅传感器坐标。
        /// </summary>
        /// <param name="imagePoint">当前位图内的点击坐标，原点为位图左上角，单位为像素，可包含小数。</param>
        /// <param name="calibrationGroup">显示该位图时的标定组名称，未设置时无法计算。</param>
        /// <param name="cameraKey">拍摄该位图的相机键，例如 Cam1，未设置时无法计算。</param>
        /// <returns>信息栏后缀，成功时显示毫米值，缺少标定或转换失败时显示 z:--，其他视图返回空字符串。</returns>
        /// <remarks>由图像控件在 UI 线程调用。同步读取标定矩阵，加载原生库失败时记录异常供排查。</remarks>
        private string GetSimulationImagePointInfo(System.Windows.Point imagePoint, string calibrationGroup, string cameraKey)
        {
            if (showImageComboBox.SelectedIndex != 0)
                return string.Empty;

            const string unavailable = "  z:--";
            if (calibrationGroup == null || cameraKey == null
                || !Params.Param.TryGetValue(calibrationGroup, out var cameraSettings) || !cameraSettings.TryGetValue(cameraKey, out var camera)
                || !Params.CamPar.TryGetValue(calibrationGroup, out var intrinsics) || !intrinsics.TryGetValue(cameraKey, out var intrinsic)
                || !Params.LightToCam.TryGetValue(calibrationGroup, out var laserPlanes) || !laserPlanes.TryGetValue(cameraKey, out var lightToCam)
                || !Params.CamToCam1.TryGetValue(calibrationGroup, out var camerasToCam1) || !camerasToCam1.TryGetValue(cameraKey, out var camToCam1)
                || !Params.CenterToCam1.TryGetValue(calibrationGroup, out var centersToCam1) || !centersToCam1.TryGetValue(cameraKey, out var centerToCam1))
                return unavailable;

            try
            {
                // 图像点转换到中心坐标系,但是要减去中心到传感器外壳的距离，大概20mm
                if (Vision.TryGetImagePointCenterZ(imagePoint.X + camera.OffsetX, imagePoint.Y + camera.OffsetY,
                    intrinsic, lightToCam, camToCam1, centerToCam1, out double centerZ))
                    return $"  z:{(centerZ - 0.02) * 1000:F3} mm";
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException
                || ex is BadImageFormatException || ex is OpenCvSharpException)
            {
                Trace.TraceWarning($"标定组 {calibrationGroup} 中相机 {cameraKey} 的图像点转换到中心坐标系失败：{ex}");
            }
            return unavailable;
        }

        private void showRangeCheck_Checked(object sender, RoutedEventArgs e)
        {
            if (showRangeCheck.IsChecked == true)
            {
                if (hImage == null || hImage.IsDisposed || hImage.Empty() || imageSet == null) return;
                if (showImageComboBox.SelectedIndex != 0) showImageComboBox.SelectedIndex = 0;
            }
            else
            {
                SaveRoiRegion(true);
            }
            RefreshRoiRegion();
        }

        /// <summary>提取并显示当前图像的激光轮廓。启用角度优化时，用当前帧的投影夹角补偿轮廓宽度。</summary>
        /// <param name="sender">触发轮廓提取的按钮。</param>
        /// <param name="e">按钮单击事件，不修改事件状态。</param>
        /// <remarks>在 UI 线程读取当前图像及检测参数，并刷新轮廓视图。</remarks>
        private void runOutLineButton_Click(object sender, RoutedEventArgs e)
        {
            if (hImage == null || hImage.IsDisposed || hImage.Empty())
            {
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoImage);
                return;
            }
            if (cutSet == null && imageSet == null)
            {
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoDetectionParameters);
                return;
            }

            Mat Cam1ToTool = new Mat();
            Mat Cam1ToBase = new Mat();
            Mat CamToTool = new Mat();
            Mat CamToBase = new Mat();
            if (CamParamName == null || camKey == null
             || !Params.Param.TryGetValue(CamParamName, out var camParams) || !camParams.TryGetValue(camKey, out var camParam)
             || !Params.CamPar.TryGetValue(CamParamName, out var hCamPars) || !hCamPars.TryGetValue(camKey, out var hCamPar)
             || !Params.LightInCam.TryGetValue(CamParamName, out var LightInCams) || !LightInCams.TryGetValue(camKey, out var LightInCam)
             || !Params.LightToCam.TryGetValue(CamParamName, out var LightToCams) || !LightToCams.TryGetValue(camKey, out var LightToCam)
             || !Params.CamToCam1.TryGetValue(CamParamName, out var CamToCam1s) || !CamToCam1s.TryGetValue(camKey, out var CamToCam1)
             || !Params.CenterToCam1.TryGetValue(CamParamName, out var CenterToCam1s) || !CenterToCam1s.TryGetValue(camKey, out var CenterToCam1))

            {
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoCameraParameters);
                return;
            }

            if (!TryGetCurrentCameraHandEyeType(out CameraHandEyeType handEyeType)
                || !ValidateCurrentCameraRobotPoseFormat(handEyeType))
            {
                return;
            }
            if (handEyeType == CameraHandEyeType.SevenAxis && currentRobotPose == null)
            {
                System.Windows.Forms.MessageBox.Show("The current image has no valid robot pose containing R7.");
                return;
            }

            //根据情况提取手眼标定参数
            if (handEyeType == CameraHandEyeType.EyeInHand)
            {
                if (!Params.Cam1ToTool.TryGetValue(CamParamName, out var CamToTools) || !CamToTools.TryGetValue(camKey, out Cam1ToTool))
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara + $":Cam1ToTool");
                    return;
                }
                Cam1ToTool = Params.Cam1ToTool[CamParamName][camKey];
                CamToTool = Cam1ToTool * CamToCam1;
            }
            else if (handEyeType == CameraHandEyeType.SevenAxis)
            {
                if (!TryPredictSevenAxisCam1ToBase(CamParamName, camKey, currentRobotPose.R7, out Cam1ToBase))
                    return;
                CamToBase = Cam1ToBase * CamToCam1;
            }
            else
            {
                if (!Params.Cam1ToBase.TryGetValue(CamParamName, out var Cam1ToBases) || !Cam1ToBases.TryGetValue(camKey, out Cam1ToBase))
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara + $":Cam1ToBase");
                    return;
                }
                //眼在手外，求Cam1ToTool,需要机器人pose才可以完成转换
                Cam1ToBase = Params.Cam1ToBase[CamParamName][camKey];
                CamToBase = Cam1ToBase * CamToCam1;

            }


            // 结果保存变量
            bool getOutlineResult = false;
            hXLDCont10mm = new Mat();

            //清空3d界面
            _3DShowControl.ClearPointCloud();


            //开始检测
            Stopwatch stopwatch = new Stopwatch();
            stopwatch.Start();
            //for (int i = 0; i < 100; i++)
            //{
            if (imageSet.轮廓检测)
            {
                //激光轮廓提取
                //Mat xy = new Mat();
                //Vision.getLaserPosition(hImage, imageSet.minThreshold, out xy, camParam.OffsetX, camParam.OffsetY);


                Mat xy = new Mat();
                Mat imgCut = new Mat();
                int LeftX = 0;
                int TopY = 0;
                if (imageSet.启用裁剪)
                {
                    //Vision.cutLight(xy, camParam, hImage, imageSet, out xyCut);
                    int imageWidth, imageHeight;
                    imageWidth = hImage.Cols;
                    imageHeight = hImage.Rows;

                    LeftX = (int)(imageWidth * imageSet.LeftX);
                    TopY = (int)(imageHeight * imageSet.TopY);
                    int cutWidth = (int)((imageSet.RightX - imageSet.LeftX) * imageWidth);
                    int cutHeight = (int)((imageSet.DownY - imageSet.TopY) * imageHeight);

                    imgCut = new Mat(hImage, new OpenCvSharp.Rect(LeftX, TopY, cutWidth, cutHeight));
                }
                else
                {
                    imgCut = hImage.Clone();
                }
                Vision.getLaserPosition(imgCut, imageSet.minThreshold, imageSet.laserMinWidth, out xy, camParam.OffsetX + LeftX, camParam.OffsetY + TopY);


                if (xy.Rows > 0)
                {
                    getOutlineResult = true;
                    //坐标转换
                    //Wpf_Replace_halcon.PoseParameters robotPose = new PoseParameters();
                    List<double> robotX, robotY, robotZ;
                    Mat lightXY = new Mat();
                    //Mat xyCut = new Mat();
                    //if (imageSet.启用裁剪)
                    //{
                    //    Vision.cutLight(xy, camParam, hImage, imageSet, out xyCut);
                    //}
                    //else
                    //{
                    //    xyCut = xy;
                    //}
                    //if (xyCut.Height > 0)
                    //{


                    if (handEyeType == CameraHandEyeType.EyeInHand)
                    {
                        Vision.pointTransform2CamAndRobot(xy, hCamPar, LightInCam, LightToCam, CamToTool,
                    currentRobotPose, out lightXY, out robotX, out robotY, out robotZ);
                    }
                    else
                    {
                        //搞个robot的逆pose，后面再专门打包个算法搞逆pose
                        PoseParameters BaseInTool = Vision.PoseInv(currentRobotPose);
                        Vision.pointTransform2CamAndRobot(xy, hCamPar, LightInCam, LightToCam, CamToBase,
                            BaseInTool, out lightXY, out robotX, out robotY, out robotZ);
                    }

                    Vision.scalePoint(lightXY, cutSet, 90 - LightInCam.rx, out hXLDCont10mm);

                    if (imageSet.isUseAngleOpt)
                    {
                        //涂胶角度优化
                        //对x方向进行矫正
                        double scaleX = Vision.GetRobotAndCamAngleScale(robotAndCamAngle);
                        Mat correctionPoints = new Mat();
                        correctionPoints = hXLDCont10mm.Clone();

                        for (int id = 0; id < correctionPoints.Rows; id++)
                        {
                            correctionPoints.At<double>(id, 0) = correctionPoints.At<double>(id, 0) * scaleX;
                        }

                        hXLDCont10mm = correctionPoints.Clone();
                    }


                    Vision.ApplySizeCorrection(hXLDCont10mm, imageSet);

                }
            }
            //}
            stopwatch.Stop();
            //结束检测
            TimeSpan elapsedTime = stopwatch.Elapsed;
            double useTime = elapsedTime.TotalMilliseconds;
            runTimeLabel.Content = $"{elapsedTime.TotalMilliseconds:F3} ms";

            if (imageSet.轮廓检测)
            {
                if (getOutlineResult)
                {
                    //GlobalVarAndFunc.ShowImageData(cutSet.ShowWidth, cutSet.ShowHeight, hXLDCont10mm, ref hWindowModel, ref showing, ref olockShow);

                    //showImageComboBox.SelectedIndex = 1;
                    //showImageComboBox_SelectionChanged(null, null);
                    showImageComboBox.SelectedIndex = -1;
                    showImageComboBox.SelectedIndex = 1;


                }
            }
        }

        private void setImageButton_Click(object sender, RoutedEventArgs e)
        {
            if (carTypeComboBox.SelectedIndex >= 0)
            {
                OpenFileDialog ofd = new OpenFileDialog();
                ofd.Multiselect = true;
                ofd.Title = _3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectAFile;
                ofd.Filter = _3DLaserGlueInspection.Resources.LanguageDict.ImageBmpJpgJpegPngAllFiles;
                if (System.Windows.Forms.DialogResult.OK == ofd.ShowDialog())
                {
                    try
                    {
                        Mat hImage = new Mat(ofd.FileName, ImreadModes.Unchanged);
                        set.image?.Dispose();
                        set.image = hImage;
                        isAlter = true;
                        hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(set.image));
                    }
                    catch (Exception ex)
                    {
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.SettingFailed + ex.ToString());
                    }
                }
            }
            else
            {
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheVehicleModelFirst);
            }
        }

        private void showImage_Click(object sender, RoutedEventArgs e)
        {
            if (carTypeComboBox.SelectedIndex >= 0)
            {
                if (!set.image.Empty())
                {
                    hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(set.image));
                }
                else
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoImageSet);
                }
            }
            else
            {
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheVehicleModelFirst);
            }
        }

        private void setTrajectoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (carTypeComboBox.SelectedIndex >= 0)
            {
                if (cutSetListBox.SelectedIndex >= 0)
                {
                    if (!set.image.Empty())
                    {
                        hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(set.image));
                        while (cutSetListBox.SelectedIndex >= set.XLDDatas.Count)
                        {
                            set.XLDDatas.Add(new XLDData(set.CutSets[set.XLDDatas.Count].Name));
                        }
                        //画线
                        hWindowModel.startDraw();
                        hWindowModel.finishCreatePolylineEventHandler += finishCreatePolylineEven;
                    }
                    else
                    {
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoImageSet);
                    }
                }
                else
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheNumberOfSegmentsFirst);
                }
            }
            else
            {
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheVehicleModelFirst);
            }

        }

        /// <summary>核对显示范围内的位姿及二维标定，进入可点选的二维位置视图。</summary>
        /// <param name="sender">轨迹显示按钮，不读取其状态。</param>
        /// <param name="e">点击事件，不修改事件标记。</param>
        /// <remarks>UI 线程调用；范围缺少实际图片或提取位姿时提示并终止。</remarks>
        private void showTrajectoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (cutSetListBox.SelectedIndex >= 0 && selectCamListBox.SelectedIndex >= 0)
            {

                if (carTypeComboBox.SelectedIndex >= 0)
                {
                    if (cutSetListBox.SelectedIndex >= 0)
                    {
                        //if (!set.image.Empty())
                        //{
                        //    hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(set.image));
                        //    //绘制轨迹
                        //    while (cutSetListBox.SelectedIndex >= set.XLDDatas.Count)
                        //    {
                        //        set.XLDDatas.Add(new XLDData(set.CutSets[set.XLDDatas.Count].Name));
                        //    }
                        //    var XLDData = set.XLDDatas[cutSetListBox.SelectedIndex];



                        //    if (XLDData.ControlRows.Length > 0)
                        //    {
                        //        PointCollection points = new PointCollection();
                        //        for (int i = 0; i < XLDData.ControlRows.Length; i++)
                        //        {
                        //            System.Windows.Point point = new System.Windows.Point();
                        //            point.X = XLDData.ControlCols[i];
                        //            point.Y = XLDData.ControlRows[i];
                        //            points.Add(point);
                        //        }
                        //        hWindowModel.AddPolyline(points, Colors.Red);
                        //    }
                        //    else
                        //    {
                        //        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoTrajectorySet);
                        //    }
                        //}
                        //else
                        //{
                        //    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoImageSet);
                        //}
                        string trajectoryCamera = $"Cam{selectCamListBox.SelectedIndex + 1}";
                        if (!CamCenter3DPoseDict.ContainsKey(trajectoryCamera))
                        {
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.ThreeDTrackEmptyRunFirst);
                            return;
                        }

                        if (!TryLoadAlignedPoseRange(cutSetListBox.SelectedIndex, trajectoryCamera)) return;

                        if (pose3D.Count == 0)
                        {
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.ThreeDTrackEmptyRunFirst);
                            return;
                        }

                        if (!set.mapper.isCalib())
                        {
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.TrajectoryNotMappedSetFirst);
                            return;
                        }

                        List<double[]> results = set.mapper.To2D(pose3D);
                        for (int i = 0; i < results.Count; i++)
                            Console.WriteLine($"({pose3D[i][0]:F2}, {pose3D[i][1]:F2},{pose3D[i][2]:F2}, {results[i][0]:F2},{results[i][1]:F2})");

                        if (results.Count == 0)
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoTrajectorySet);
                        else
                            OpenTrajectoryLocationView();


                    }
                    else
                    {
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheNumberOfSegmentsFirst);
                    }
                }
                else
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheVehicleModelFirst);
                }
            }

            else
            {
                //请先选择车型、路线和相机，并执行3D点云提取。
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.SelectVehicleRouteCameraFirst);
                return;

            }
        }

        private void runTrajectoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (carTypeComboBox.SelectedIndex >= 0)
            {
                if (cutSetListBox.SelectedIndex >= 0)
                {
                    //初始显示
                    if (set.image.Empty())
                    {
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoImageSet);
                        return;
                    }
                    hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(set.image));
                    while (cutSetListBox.SelectedIndex >= set.XLDDatas.Count)
                    {
                        set.XLDDatas.Add(new XLDData(set.CutSets[set.XLDDatas.Count].Name));
                    }
                    var XLDData = set.XLDDatas[cutSetListBox.SelectedIndex];
                    if (XLDData.ControlRows.Length <= 0)
                    {
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoTrajectorySet);
                        return;
                    }
                    if (set.CutSets[cutSetListBox.SelectedIndex].StartImageIndex > set.CutSets[cutSetListBox.SelectedIndex].EndImageIndex)
                    {
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.StartIndexIsGreaterThanEndIndex);
                        return;
                    }
                    int size = set.CutSets[cutSetListBox.SelectedIndex].Size;
                    int step = set.CutSets[cutSetListBox.SelectedIndex].EndImageIndex - set.CutSets[cutSetListBox.SelectedIndex].StartImageIndex + 1;
                    //显示折线
                    Vision.XLDDataDivide(XLDData, step, out var rows, out var cols, out var angles);

                    PointCollection points = new PointCollection();
                    for (int i = 0; i < step; i++)
                    {
                        System.Windows.Point point = new System.Windows.Point();
                        point.X = cols[i];
                        point.Y = rows[i];
                        points.Add(point);
                    }
                    hWindowModel.AddPolyline(points, Colors.Blue);

                    //结果颜色显示，显示交叉
                    Task.Run(() =>
                    {
                        for (int i = 0; i < rows.Count; i++)
                        {
                            //Thread.Sleep(20);
                            //if (i % 500 == 450 || i % 500 == 451 || i % 500 == 452 || i % 500 == 453)
                            if (i % 10 == 0)

                            {
                                //HXLDCont hXLDCont = new HXLDCont();
                                //hXLDCont.GenCrossContourXld(rows[i].D, cols[i].D, size, angles[i].D);
                                ////hXLDCont.GenRectangle2ContourXld(rows[i], cols[i], 0, 1, 1);
                                //hWindowControl.DispObj(hXLDCont, null, "red");
                                //hXLDCont.Dispose();
                                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                                {
                                    GlobalVarAndFunc.AddCrossContour(size, rows[i], cols[i], angles[i], Colors.Red, ref hWindowModel);
                                });
                            }
                            else
                            {
                                //HXLDCont hXLDCont = new HXLDCont();
                                //hXLDCont.GenCrossContourXld(rows[i].D, cols[i].D, size, angles[i].D);
                                //hWindowControl.DispObj(hXLDCont, null, "green");
                                //hXLDCont.Dispose();
                                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                                {
                                    GlobalVarAndFunc.AddCrossContour(size, rows[i], cols[i], angles[i], Colors.Green, ref hWindowModel);
                                });
                            }
                        }
                    });
                }
                else
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheNumberOfSegmentsFirst);
                }
            }
            else
            {
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheVehicleModelFirst);
            }

        }


        /// <summary>按参数数量调整导航列表，显示每个固定参数 ID 对应的本批实际图片 ID。</summary>
        /// <param name="sender">参数数量输入框，不读取其具体实例。</param>
        /// <param name="e">文本变化事件，不修改事件标记。</param>
        /// <remarks>UI 线程调用；输入不完整时等待后续输入，不改变实际采集图片数量。</remarks>
        private void imageCountNumericUpDown_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!int.TryParse(imageCountNumericUpDown.Text, out int ImageNum) || ImageNum < 0) return;
            if (selectPictureListBox != null)
            {
                while (selectPictureListBox.Items.Count < ImageNum)
                {
                    selectPictureListBox.Items.Add(selectPictureListBox.Items.Count);
                }
                while (selectPictureListBox.Items.Count > ImageNum)
                {
                    selectPictureListBox.Items.RemoveAt(selectPictureListBox.Items.Count - 1);
                }
            }
            RefreshParameterImageList();
        }

        private void Show2DWindow()
        {
            hWindowModel.Visibility = Visibility.Visible;
            _3DShowControl.Visibility = Visibility.Hidden;

        }
        private void Show3DWindow()
        {
            hWindowModel.Visibility = Visibility.Hidden;
            _3DShowControl.Visibility = Visibility.Visible;

        }

        /// <summary>切换当前位置的显示方式。融合截面页预览几何，普通浏览三维涂胶结果时按当前检测段配置刷新检测结果。</summary>
        /// <param name="sender">显示方式选择控件，不读取其实例。</param>
        /// <param name="e">选择变化事件，不修改事件标记。</param>
        /// <remarks>在 UI 线程更新二维、三维显示并清空上一个视图的像素信息；当前位姿缺图时，二维位置视图仍可浏览其余可用帧。</remarks>
        private void showImageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (hWindowModel != null)
                hWindowModel.infoLabel.Content = string.Empty;

            if (showImageComboBox.SelectedIndex == GlueDetectionResultView && IsFusionInspectionActive)
            {
                SaveOriginalImageRegions(true);
                UpdateFusionView(LaserSectionFusion.EvaluationMode.Inspection);
                return;
            }
            if (showImageComboBox.SelectedIndex == LaserSectionView)
            {
                SaveOriginalImageRegions(true);
                UpdateFusionPreview(true);
                return;
            }
            if (showImageComboBox.SelectedIndex == TrajectoryPositionView)
            {
                SaveOriginalImageRegions(true);
                ShowTrajectoryLocation();
                return;
            }

            if (cutSetListBox.SelectedIndex < 0 || selectCamListBox.SelectedIndex < 0 || selectPictureListBox.SelectedIndex < 0 || robotPoseKeys.Count < 0)
            {
                return;
            }

            if (showImageComboBox.SelectedIndex < 0)
            {
                return;
            }

            int actualImageId = GetAlignedImageId(cutSetListBox.SelectedIndex, selectCamListBox.SelectedIndex, selectPictureListBox.SelectedIndex);
            if (showImageComboBox.SelectedIndex == 4 && actualImageId < 0)
            {
                hWindowModel.Clear();
                return;
            }
            SaveOriginalImageRegions(true);
            if (showImageComboBox.SelectedIndex != 2 && showImageComboBox.SelectedIndex != 4)
            {
                Show2DWindow();
            }
            else
            {
                Show3DWindow();
            }
            hWindowModel.RemoveRect("detRect");
            hWindowModel.RemoveRect("baseLineRegion1");
            hWindowModel.RemoveRect("baseLineRegion2");
            hWindowModel.RemoveRect(GlueRoiId);
            switch (showImageComboBox.SelectedIndex)
            {
                case 0:
                    ShowOriginalImage();
                    break;
                case 1:
                    if (hXLDCont10mm != null && !hXLDCont10mm.Empty())
                    {

                        GlobalVarAndFunc.ShowImageData(cutSet.ShowWidth, cutSet.ShowHeight, cutSet, hXLDCont10mm, ref hWindowModel, ref showing, ref olockShow);
                    }
                    else
                    {
                        hWindowModel.SetImageSource(null);
                    }
                    break;
                case 3:
                    if (hXLDCont10mm3D != null && !hXLDCont10mm3D.Empty())
                    {
                        GlobalVarAndFunc.ShowImageData(cutSet.ShowWidth, cutSet.ShowHeight, cutSet, cutSet.imageSet[selectCamListBox.SelectedIndex][selectPictureListBox.SelectedIndex],
                            hXLDCont10mm3D, outMaxRegion, outRegionRectangle2, resultData, bResult, ref hWindowModel, ref showing, ref olockShow);
                    }
                    else
                    {
                        hWindowModel.SetImageSource(null);
                    }
                    break;

                case 2:
                    _3DShowControl.ClearPointCloud();
                    Thread.Sleep(100);
                    if (Point3DXsDict.Count > 0)
                    {
                        _3DShowControl.RefreshOn(100, true);

                        //显示相机中心的轨迹
                        foreach (var camKey in CamCenter3DPoseDict.Keys) //相机
                        {
                            var dictCam3DPoses = CamCenter3DPoseDict[camKey];

                            foreach (var dictCam3DPose in dictCam3DPoses) //分段
                            {

                                int imageID = 0;
                                foreach (var dictCam3DPoseKey in dictCam3DPose.Keys)
                                {
                                    var dictCam3DPoseVal = dictCam3DPose[dictCam3DPoseKey];

                                    _3DShowControl.AddPoint(dictCam3DPoseVal.x, dictCam3DPoseVal.y, dictCam3DPoseVal.z, 4);

                                    imageID++;
                                }
                            }
                        }

                        //显示检测点云
                        foreach (var camKey in Point3DXsDict.Keys) //相机
                        {
                            int cameraIndex = int.Parse(camKey.Substring(3)) - 1;
                            var dictRobotX = Point3DXsDict[camKey];
                            var dictRobotY = Point3DYsDict[camKey];
                            var dictRobotZ = Point3DZsDict[camKey];


                            for (int i = 0; i < dictRobotX.Count; i++)
                            {
                                List<double> colorScale;

                                foreach (var dictRobotPointKey in dictRobotX[i].Keys)
                                {
                                    if (!IsWithinDisplayParameterRange(i, cameraIndex, dictRobotPointKey)) continue;
                                    var x = dictRobotX[i][dictRobotPointKey];
                                    var y = dictRobotY[i][dictRobotPointKey];
                                    var z = dictRobotZ[i][dictRobotPointKey];

                                    colorScale = new List<double>();
                                    //计算显示颜色
                                    for (int j = 0; j < z.Count; j++)
                                    {
                                        double color = ((z[j] - cutSet.ShowColorMin / 1000) / ((cutSet.ShowColorMax - cutSet.ShowColorMin) / 1000));

                                        colorScale.Add(color);
                                    }
                                    _3DShowControl.AddPointCloud(x, y, z, colorScale);
                                }
                            }
                        }


                        _3DShowControl.RefreshOFF();
                        _3DShowControl.RefreshPoints();

                    }



                    break;

                case 4:

                    _3DShowControl.ClearPointCloud();
                    Thread.Sleep(100);
                    if (robotPoseValues.Count > 0)
                    {
                        _3DShowControl.RefreshOn(100, true);

                        //显示机器人轨迹
                        Mat Cam1ToTool = new Mat();
                        Mat Cam1ToBase = new Mat();
                        Mat CamToTool = new Mat();
                        Mat CamToBase = new Mat();
                        if (CamParamName == null || camKey == null
                         || !Params.Param.TryGetValue(CamParamName, out var camParams) || !camParams.TryGetValue(camKey, out var camParam)
                         || !Params.CamPar.TryGetValue(CamParamName, out var hCamPars) || !hCamPars.TryGetValue(camKey, out var hCamPar)
                         || !Params.LightInCam.TryGetValue(CamParamName, out var LightInCams) || !LightInCams.TryGetValue(camKey, out var LightInCam)
                         || !Params.LightToCam.TryGetValue(CamParamName, out var LightToCams) || !LightToCams.TryGetValue(camKey, out var LightToCam)
                         || !Params.CamToCam1.TryGetValue(CamParamName, out var CamToCam1s) || !CamToCam1s.TryGetValue(camKey, out var CamToCam1)
                         || !Params.CenterToCam1.TryGetValue(CamParamName, out var CenterToCam1s) || !CenterToCam1s.TryGetValue(camKey, out var CenterToCam1))

                         {
                             System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoCameraParameters);
                             goto showCamPoseFinish;
                         }

                        if (!TryGetCurrentCameraHandEyeType(out CameraHandEyeType handEyeType)
                            || !ValidateCurrentCameraRobotPoseFormat(handEyeType))
                        {
                            goto showCamPoseFinish;
                        }

                        //根据情况提取手眼标定参数
                        if (handEyeType == CameraHandEyeType.EyeInHand)
                        {
                            if (!Params.Cam1ToTool.TryGetValue(CamParamName, out var CamToTools) || !CamToTools.TryGetValue(camKey, out Cam1ToTool))
                            {
                                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara + $":Cam1ToTool");
                                goto showCamPoseFinish;
                            }
                            Cam1ToTool = Params.Cam1ToTool[CamParamName][camKey];
                            CamToTool = Cam1ToTool * CamToCam1;
                        }
                        else if (handEyeType == CameraHandEyeType.EyeToHand)
                        {
                            if (!Params.Cam1ToBase.TryGetValue(CamParamName, out var Cam1ToBases) || !Cam1ToBases.TryGetValue(camKey, out Cam1ToBase))
                            {
                                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara + $":Cam1ToBase");
                                goto showCamPoseFinish;
                            }
                            //眼在手外，求Cam1ToTool,需要机器人pose才可以完成转换
                            Cam1ToBase = Params.Cam1ToBase[CamParamName][camKey];
                            CamToBase = Cam1ToBase * CamToCam1;

                        }
                        else if (handEyeType == CameraHandEyeType.SevenAxis)
                        {
                            // Cam1ToBase is predicted separately for every recorded R7 value.
                        }

                        for (int i = 0; i < robotPoseValues.Count; i++)
                        {
                            var dictRobotPoseVal = robotPoseValues[i];
                            if (handEyeType == CameraHandEyeType.SevenAxis)
                            {
                                Mat predictedCam1ToBase;
                                if (!TryPredictSevenAxisCam1ToBase(CamParamName, camKey, dictRobotPoseVal.R7, out predictedCam1ToBase))
                                    goto showCamPoseFinish;
                                Cam1ToBase.Dispose();
                                Cam1ToBase = predictedCam1ToBase;
                            }

                            if (handEyeType == CameraHandEyeType.EyeInHand)
                            {
                                //改为添加相机中心的坐标
                                Mat ToolToBase = new Mat();
                                Mat CenterToBase = new Mat();
                                PoseParameters centerInBase = new PoseParameters();
                                Vision.poseToHomMat3d(dictRobotPoseVal.PoseType, dictRobotPoseVal.x, dictRobotPoseVal.y, dictRobotPoseVal.z, dictRobotPoseVal.rx, dictRobotPoseVal.ry, dictRobotPoseVal.rz, ToolToBase.CvPtr);
                                CenterToBase = ToolToBase * Cam1ToTool * CenterToCam1;
                                centerInBase.PoseType = 2;
                                Vision.HomMat3dToPose(centerInBase.PoseType, out double centerX, out double centerY, out double centerZ, out double centerRX, out double centerRY, out double centerRZ, CenterToBase.CvPtr);
                                centerInBase.x = centerX;
                                centerInBase.y = centerY;
                                centerInBase.z = centerZ;
                                centerInBase.rx = centerRX;
                                centerInBase.ry = centerRY;
                                centerInBase.rz = centerRZ;



                                //获取机器人位姿
                                long imageKey = ImageKeys[cutSetListBox.SelectedIndex][camKey][actualImageId];

                                if (robotPoseKeys[i] < imageKey)//循环到的姿态晚于等于图片，处理
                                {
                                    //对于当前前后点，前面的显示蓝，后面的显示红色
                                    _3DShowControl.AddPoint(centerInBase.x, centerInBase.y, centerInBase.z, 0);
                                }
                                else
                                {
                                    //对于当前前后点，前面的显示蓝，后面的显示红色
                                    _3DShowControl.AddPoint(centerInBase.x, centerInBase.y, centerInBase.z, 4);
                                }
                            }
                            else
                            {
                                //也改为添加相机中心的坐标，但是这里是法兰盘的坐标系
                                PoseParameters BaseInTool = Vision.PoseInv(dictRobotPoseVal);
                                Mat BaseToTool = new Mat();
                                PoseParameters centerInTool = new PoseParameters();
                                Vision.poseToHomMat3d(BaseInTool.PoseType, BaseInTool.x, BaseInTool.y, BaseInTool.z, BaseInTool.rx, BaseInTool.ry, BaseInTool.rz, BaseToTool.CvPtr);
                                Mat CenterToTool = new Mat();
                                CenterToTool = BaseToTool * Cam1ToBase * CenterToCam1;

                                centerInTool.PoseType = 2;
                                Vision.HomMat3dToPose(centerInTool.PoseType, out double centerX, out double centerY, out double centerZ, out double centerRX, out double centerRY, out double centerRZ, CenterToTool.CvPtr);
                                centerInTool.x = centerX;
                                centerInTool.y = centerY;
                                centerInTool.z = centerZ;
                                centerInTool.rx = centerRX;
                                centerInTool.ry = centerRY;
                                centerInTool.rz = centerRZ;


                                //获取机器人位姿
                                long imageKey = ImageKeys[cutSetListBox.SelectedIndex][camKey][actualImageId];

                                if (robotPoseKeys[i] < imageKey)//循环到的姿态晚于等于图片，处理
                                {
                                    //对于当前前后点，前面的显示蓝，后面的显示红色
                                    _3DShowControl.AddPoint(centerInTool.x, centerInTool.y, centerInTool.z, 0);
                                }
                                else
                                {
                                    //对于当前前后点，前面的显示蓝，后面的显示红色
                                    _3DShowControl.AddPoint(centerInTool.x, centerInTool.y, centerInTool.z, 4);
                                }
                            }
                        }


                        //显示相机位姿
                        if (cutSetListBox.SelectedIndex >= 0 && selectCamListBox.SelectedIndex >= 0 && selectPictureListBox.SelectedIndex >= 0 && robotPoseKeys.Count > 0)
                        {
                            int indexRobotPose = 1;

                            //获取机器人位姿
                            long imageKey = ImageKeys[cutSetListBox.SelectedIndex][camKey][actualImageId];

                            while (robotPoseKeys[indexRobotPose] < imageKey)//循环到的姿态晚于等于图片，处理
                            {

                                indexRobotPose++;
                            }
                            Wpf_Replace_halcon.PoseParameters robotPose = new PoseParameters();
                            HMatrixTransform.mathHPose(robotPoseValues[indexRobotPose - 1],
                                                                   robotPoseValues[indexRobotPose], out robotPose,
                                                                   (imageKey - robotPoseKeys[indexRobotPose - 1]) /
                                                                   (double)(robotPoseKeys[indexRobotPose] - robotPoseKeys[indexRobotPose - 1])
                                                                   );
                            if (handEyeType == CameraHandEyeType.SevenAxis)
                            {
                                Mat predictedCam1ToBase;
                                if (!TryPredictSevenAxisCam1ToBase(CamParamName, camKey, robotPose.R7, out predictedCam1ToBase))
                                    goto showCamPoseFinish;
                                Cam1ToBase.Dispose();
                                Cam1ToBase = predictedCam1ToBase;
                            }

                            //计算相机位姿
                            if (handEyeType == CameraHandEyeType.EyeInHand)
                            {
                                Mat ToolToBase = new Mat();
                                Vision.poseToHomMat3d(robotPose.PoseType, robotPose.x, robotPose.y, robotPose.z, robotPose.rx, robotPose.ry, robotPose.rz, ToolToBase.CvPtr);

                                CamToBase = ToolToBase * Cam1ToTool * CamToCam1;

                                double camInBaseX, camInBaseY, camInBaseZ, camInBaseRX, camInBaseRY, camInBaseRZ;

                                Vision.HomMat3dToPose(2, out camInBaseX, out camInBaseY, out camInBaseZ, out camInBaseRX, out camInBaseRY, out camInBaseRZ, CamToBase.CvPtr);

                                //显示相机 暂时先显示点
                                _3DShowControl.AddCoord(camInBaseX, camInBaseY, camInBaseZ, camInBaseRX, camInBaseRY, camInBaseRZ, 0.1);
                            }
                            else
                            {
                                //眼在手外时，显示法兰盘坐标系下的位姿
                                PoseParameters BaseInTool = Vision.PoseInv(robotPose);
                                Mat BaseToTool = new Mat();
                                PoseParameters centerInTool = new PoseParameters();
                                Vision.poseToHomMat3d(BaseInTool.PoseType, BaseInTool.x, BaseInTool.y, BaseInTool.z, BaseInTool.rx, BaseInTool.ry, BaseInTool.rz, BaseToTool.CvPtr);


                                CamToTool = BaseToTool * Cam1ToBase * CamToCam1;

                                double camInToolX, camInToolY, camInToolZ, camInToolRX, camInToolRY, camInToolRZ;

                                Vision.HomMat3dToPose(2, out camInToolX, out camInToolY, out camInToolZ, out camInToolRX, out camInToolRY, out camInToolRZ, CamToTool.CvPtr);

                                //显示相机 暂时先显示点
                                _3DShowControl.AddCoord(camInToolX, camInToolY, camInToolZ, camInToolRX, camInToolRY, camInToolRZ, 0.1);

                            }



                        }

                    showCamPoseFinish:
                        _3DShowControl.RefreshOFF();
                        _3DShowControl.RefreshPoints();

                    }


                    break;

            }
        }

        /// <summary>在二维位置视图中选中命中的固定参数行，通过原列表流程加载实际图片和参数。</summary>
        /// <param name="sender">设置界面的二维轨迹控件，不读取其实例。</param>
        /// <param name="e">左键释放事件，成功定位列表项时标记为已处理。</param>
        /// <remarks>仅在 UI 线程调用。列表同步触发选择事件，当前调用期间允许刷新黄点且保留视口。自动测试或范围矫正时不接受点选。</remarks>
        private void VisionTrajectory_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (showImageComboBox.SelectedIndex != TrajectoryPositionView || isAuto || isCorrectingRange
                || !selectPictureListBox.IsEnabled
                || !hWindowModel.TryPickTrajectoryPoint(e, visionTrajectoryPoints, out int parameterId)
                || parameterId < 0 || parameterId >= selectPictureListBox.Items.Count)
                return;

            selectingTrajectoryPoint = true;
            try
            {
                selectPictureListBox.SelectedIndex = parameterId;
                selectPictureListBox.ScrollIntoView(selectPictureListBox.SelectedItem);
                ShowTrajectoryLocation();
            }
            finally
            {
                selectingTrajectoryPoint = false;
            }
            e.Handled = true;
        }

        /// <summary>打开轨迹点选视图，已在该视图时按当前标定和数据重新绘制。</summary>
        /// <remarks>在 UI 线程调用。首次切换由下拉框选择事件加载，重复打开直接刷新现有视图。</remarks>
        private void OpenTrajectoryLocationView()
        {
            if (showImageComboBox.SelectedIndex == TrajectoryPositionView)
                ShowTrajectoryLocation();
            else
                showImageComboBox.SelectedIndex = TrajectoryPositionView;
        }

        /// <summary>
        /// 显示当前检测段及相机的二维位置。按固定参数 ID 找到实际图片，再用当前标定将图片中心位姿投影到二维图。
        /// 经图上点选切换列表时只移动黄点，连续点选可沿用同一视野。
        /// </summary>
        /// <remarks>仅在 UI 线程调用；未标定或缺少底图时清空旧点。显示控件持有转换后的图像，底图矩阵仍由设置持有。</remarks>
        private void ShowTrajectoryLocation()
        {
            Show2DWindow();
            int segmentIndex = cutSetListBox.SelectedIndex;
            int cameraIndex = selectCamListBox.SelectedIndex;
            int selectedParameter = selectPictureListBox.SelectedIndex;
            hWindowModel.RemoveChildren(showCheckPoint);
            showCheckPoint = null;

            if (!selectingTrajectoryPoint)
            {
                visionTrajectoryPoints.Clear();
                if (set?.image == null || set.image.IsDisposed || set.image.Empty())
                {
                    hWindowModel.SetImageSource(null);
                    if (set != null)
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoImageSet);
                    return;
                }

                hWindowModel.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(set.image));
                if (segmentIndex < 0 || segmentIndex >= set.CutSets.Count || cameraIndex < 0)
                    return;
                if (!set.mapper.isCalib())
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.TrajectoryNotMappedSetFirst);
                    return;
                }

                var settings = set.CutSets[segmentIndex];
                int firstParameter = Math.Max(0, settings.StartImageIndex);
                int endParameter = Math.Min(selectPictureListBox.Items.Count, settings.EndImageIndex);
                // 沿用轨迹标定的结束 ID 不包含规则；未配置有效范围时显示当前相机的可用位置。
                if (endParameter <= firstParameter)
                {
                    firstParameter = 0;
                    endParameter = selectPictureListBox.Items.Count;
                }

                for (int parameterId = firstParameter; parameterId < endParameter; parameterId++)
                {
                    if (TryProjectTrajectoryImage(segmentIndex, cameraIndex, parameterId, out var position, out _))
                        visionTrajectoryPoints.Add((position, parameterId));
                }

                if (visionTrajectoryPoints.Count > 0)
                    hWindowModel.AddPoints(visionTrajectoryPoints.Select(candidate => candidate.Position), Colors.Blue);
            }

            if (selectedParameter < 0)
                return;
            foreach (var candidate in visionTrajectoryPoints)
            {
                if (candidate.Item != selectedParameter)
                    continue;
                showCheckPoint = hWindowModel.AddCircle(candidate.Position, 5, Colors.Yellow);
                return;
            }

            // 手动选中的参数可能在轨迹显示范围外，仍显示该图片原有的黄点。
            if (TryProjectTrajectoryImage(segmentIndex, cameraIndex, selectedParameter, out var selectedPosition, out string error))
                showCheckPoint = hWindowModel.AddCircle(selectedPosition, 5, Colors.Yellow);
            else if (visionTrajectoryPoints.Count == 0 && robotPoseKeys.Count > 0 && !string.IsNullOrEmpty(error))
                System.Windows.Forms.MessageBox.Show(error);
        }

        /// <summary>用实际图片的采集位姿和现有轨迹标定，计算黄点和点击候选共用的二维图像坐标。</summary>
        /// <param name="segmentIndex">当前车型中从零开始的检测段索引。</param>
        /// <param name="cameraIndex">当前检测段中从零开始的相机索引。</param>
        /// <param name="parameterId">列表中从零开始的固定参数 ID，先按本批起点偏移换算为实际图片 ID。</param>
        /// <param name="position">成功时为底图上的列、行坐标，单位为图像像素；失败时为默认值。</param>
        /// <param name="error">位姿或标定数据不可用时的原因；缺图、投影越界或成功时为空。</param>
        /// <returns>实际图片有有效位姿且投影点在底图范围内时为 true。</returns>
        /// <remarks>只在当前车型已标定且底图可用时调用；临时位姿转换矩阵由既有计算函数释放。</remarks>
        private bool TryProjectTrajectoryImage(int segmentIndex, int cameraIndex, int parameterId,
            out System.Windows.Point position, out string error)
        {
            position = default(System.Windows.Point);
            error = null;
            int imageId = GetAlignedImageId(segmentIndex, cameraIndex, parameterId);
            if (imageId < 0 || !TryGetImageCenterPose(segmentIndex, cameraIndex, imageId, out var center, out error))
                return false;

            double[] coordinates = set.mapper.To2D(new[] { center.x, center.y, center.z });
            double col = coordinates[0];
            double row = coordinates[1];
            if (!IsFiniteCorrectionValue(col) || !IsFiniteCorrectionValue(row)
                || col < 0 || col >= set.image.Cols || row < 0 || row >= set.image.Rows)
                return false;

            position = new System.Windows.Point(col, row);
            return true;
        }

        Dictionary<string, Task> tasks = new Dictionary<string, Task>();//相机-处理任务
        /// <summary>按实际采集顺序提取各段点云，每张图片使用本批映射后的固定参数 ID；融合段辅助图按 Cam1 对齐。</summary>
        /// <param name="sender">点云提取按钮，不读取其状态。</param>
        /// <param name="e">点击事件，不修改事件标记。</param>
        /// <remarks>UI 线程准备映射后启动既有后台任务；任务只读映射，提取期间沿用既有操作约束。</remarks>
        /// <summary>按当前参数批量提取三维点云并检测涂胶。每帧联合提取检测轮廓和基准点，再按各自原图窗口取点。</summary>
        /// <param name="sender">触发点云提取的按钮。</param>
        /// <param name="e">按钮单击事件，不修改事件状态。</param>
        /// <remarks>沿用原有后台任务和界面调度流程；临时轮廓归原处理流程释放，ROI 索引不持有图像资源。</remarks>
        private void get3DDataButton_Click(object sender, RoutedEventArgs e)
        {
            if (!TryGetCurrentCameraHandEyeType(out CameraHandEyeType handEyeType)
                || !ValidateCurrentCameraRobotPoseFormat(handEyeType))
            {
                return;
            }

            _3DShowControl.ClearPointCloud();
            Thread.Sleep(100);

            //数据清空
            Params.Param.TryGetValue(CamParamName, out var camParamsTmp);
            List<string> camKeyList = camParamsTmp.Keys.ToList();

            tasks.Clear();
            CamCenter3DPoseDict.Clear();

            Robot3DPoseDict.Clear();
            Point3DXsDict.Clear();
            Point3DYsDict.Clear();
            Point3DZsDict.Clear();

            //画面切换
            showImageComboBox.SelectedIndex = -1;
            showImageComboBox.SelectedIndex = 2;



            // 3D 每隔100毫秒再刷新一下结果
            _3DShowControl.RefreshOn(100, true);

            var selectedCutSet = set.CutSets[cutSetListBox.SelectedIndex];
            // 后台任务使用启动时的映射快照，界面重新对齐不会改变正在处理的帧所用参数 ID。
            var alignmentSnapshot = new Dictionary<string, int?>(imageParameterOffsets);

            int camID = -1;

            //相机循环
            foreach (var camKey in camKeyList)
            {
                camID += 1;
                int currentCamID = int.Parse(camKey.Substring(3)) - 1;

                //判断是否启用相机
                bool CamEnabled = camKey == "Cam1" ? selectedCutSet.CamEnabled[0] :
                        camKey == "Cam2" ? selectedCutSet.CamEnabled[1] :
                        camKey == "Cam3" ? selectedCutSet.CamEnabled[2] :
                        selectedCutSet.CamEnabled[3];

                if (CamEnabled)
                {
                    //多线程循环
                    tasks.Add(camKey, Task.Run((Action)(() =>
                {
                    string camKeyCopy = camKey.ToString();
                    int indexRobotPose = 1;
                    //int indexTaskCut = 0;//指示正在图像处理段数

                    //数据初始化
                    var dictRobotPoseList = new SynchronizedList<Dictionary<long, PoseParameters>>();
                    Robot3DPoseDict.Add(camKeyCopy, dictRobotPoseList);

                    var dictCam3DPoseList = new SynchronizedList<Dictionary<long, PoseParameters>>();
                    CamCenter3DPoseDict.Add(camKeyCopy, dictCam3DPoseList);

                    var dictXList = new SynchronizedList<Dictionary<long, List<double>>>();
                    Point3DXsDict.Add(camKeyCopy, dictXList);
                    var dictYList = new SynchronizedList<Dictionary<long, List<double>>>();
                    Point3DYsDict.Add(camKeyCopy, dictYList);
                    var dictZList = new SynchronizedList<Dictionary<long, List<double>>>();
                    Point3DZsDict.Add(camKeyCopy, dictZList);


                    if (robotPoseKeys.Count() < 1)
                    {
                        return;
                    }
                    // 段循环
                    pointsSave = new List<double[]>();

                    for (int indexTaskCut = 0; indexTaskCut < Images.Count; indexTaskCut++)
                    {
                        if (indexTaskCut >= set.CutSets.Count || !Images[indexTaskCut].ContainsKey(camKeyCopy)) continue;
                        var cutSet = set.CutSets[indexTaskCut];
                        alignmentSnapshot.TryGetValue(GetAlignmentKey(indexTaskCut, currentCamID), out int? offsetSnapshot);
                        var imageDict = Images[indexTaskCut][camKeyCopy];
                        var cameraKeys = GetActualImageKeys(indexTaskCut, currentCamID);
                        Dictionary<int, int> fusionMap = null;
                        if (cutSet.UseLaserSectionFusion && currentCamID > 0)
                        {
                            fusionMap = new Dictionary<int, int>();
                            var referenceKeys = GetActualImageKeys(indexTaskCut, 0);
                            alignmentSnapshot.TryGetValue(GetAlignmentKey(indexTaskCut, 0), out int? anchorOffset);
                            int parameterCount = Math.Min(cutSet.ImageNum, cutSet.imageSet[currentCamID].Count);
                            for (int parameter = 0; parameter < parameterCount; parameter++)
                            {
                                int anchorId = ImageParameterAlignment.GetImageId(parameter, anchorOffset, referenceKeys?.Count ?? 0);
                                int peerId = LaserSectionFusion.MatchImage(referenceKeys, anchorId, cameraKeys);
                                if (peerId >= 0) fusionMap.Add(peerId, parameter);
                            }
                        }

                        var dictRobotPose = new Dictionary<long, PoseParameters>();

                        Robot3DPoseDict[camKeyCopy].Add(dictRobotPose);

                        var dictCamPose = new Dictionary<long, PoseParameters>();
                        CamCenter3DPoseDict[camKeyCopy].Add(dictCamPose);

                        var dictX = new Dictionary<long, List<double>>();
                        Point3DXsDict[camKeyCopy].Add(dictX);
                        var dictY = new Dictionary<long, List<double>>();
                        Point3DYsDict[camKeyCopy].Add(dictY);
                        var dictZ = new Dictionary<long, List<double>>();
                        Point3DZsDict[camKeyCopy].Add(dictZ);
                        // 图片循环
                        int indexImage = -1;
                        foreach (var camTimeKey in cameraKeys)
                        {
                            indexImage += 1;

                            int parameterId = ImageParameterAlignment.GetParameterId(indexImage, offsetSnapshot,
                                Math.Min(cutSet.ImageNum, cutSet.imageSet[currentCamID].Count));
                            if (fusionMap != null && !fusionMap.TryGetValue(indexImage, out parameterId)) continue;
                            if (parameterId < 0) continue;
                            var imageSet = cutSet.imageSet[currentCamID][parameterId];


                            while (indexRobotPose < robotPoseKeys.Count && robotPoseKeys[indexRobotPose] < camTimeKey)
                            {

                                indexRobotPose++;
                            }

                            if (indexRobotPose >= robotPoseKeys.Count) continue;
                            Mat hImage_tmp = imageDict[camTimeKey].Clone();
                            if (hImage_tmp == null)
                            {
                                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoImage);
                                return;
                            }
                            if (cutSet == null && imageSet == null)
                            {
                                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoDetectionParameters);
                                return;
                            }

                            Mat Cam1ToTool = new Mat();
                            Mat Cam1ToBase = new Mat();
                            Mat CamToTool = new Mat();
                            Mat CamToBase = new Mat();
                            if (CamParamName == null || camKey == null
                             || !Params.Param.TryGetValue(CamParamName, out var camParams) || !camParams.TryGetValue(camKey, out var camParam)
                             || !Params.CamPar.TryGetValue(CamParamName, out var hCamPars) || !hCamPars.TryGetValue(camKey, out var hCamPar)
                             || !Params.LightInCam.TryGetValue(CamParamName, out var LightInCams) || !LightInCams.TryGetValue(camKey, out var LightInCam)
                             || !Params.LightToCam.TryGetValue(CamParamName, out var LightToCams) || !LightToCams.TryGetValue(camKey, out var LightToCam)
                             || !Params.CamToCam1.TryGetValue(CamParamName, out var CamToCam1s) || !CamToCam1s.TryGetValue(camKey, out var CamToCam1)
                             || !Params.CenterToCam1.TryGetValue(CamParamName, out var CenterToCam1s) || !CenterToCam1s.TryGetValue(camKey, out var CenterToCam1))

                            {
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoCameraParameters);
                                return;
                            }

                            //根据情况提取手眼标定参数
                            if (handEyeType == CameraHandEyeType.EyeInHand)
                            {
                                if (!Params.Cam1ToTool.TryGetValue(CamParamName, out var CamToTools) || !CamToTools.TryGetValue(camKey, out Cam1ToTool))
                                {
                                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara + $":Cam1ToTool");
                                    return;
                                }
                                Cam1ToTool = Params.Cam1ToTool[CamParamName][camKey];
                                CamToTool = Cam1ToTool * CamToCam1;
                            }
                            else if (handEyeType == CameraHandEyeType.EyeToHand)
                            {
                                if (!Params.Cam1ToBase.TryGetValue(CamParamName, out var Cam1ToBases) || !Cam1ToBases.TryGetValue(camKey, out Cam1ToBase))
                                {
                                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara + $":Cam1ToBase");
                                    return;
                                }
                                //眼在手外，求Cam1ToTool,需要机器人pose才可以完成转换
                                Cam1ToBase = Params.Cam1ToBase[CamParamName][camKey];
                                CamToBase = Cam1ToBase * CamToCam1;

                            }
                            else if (handEyeType == CameraHandEyeType.SevenAxis)
                            {
                                // Cam1ToBase is predicted below for each recorded R7 value.
                            }

                            


                            // 结果保存变量
                            bool getOutlineResult = false;
                            //bool singleFrameExisOutline = false;
                            bool singleFrameExistGlue = false;
                            Data resultData = new Data();
                            BResult bResult = new BResult();
                            Mat outMaxRegion = new Mat();
                            Mat outRegionRectangle2 = new Mat();
                            Mat hXLDCont10mm = new Mat();
                            double PoseD = 0;
                            double V = 0;

                            double robotAndCamAngle = double.NaN;

                            //坐标转换
                            Wpf_Replace_halcon.PoseParameters robotPose = new PoseParameters();
                            HMatrixTransform.mathHPose(robotPoseValues[indexRobotPose - 1],
                                                                   robotPoseValues[indexRobotPose], out robotPose,
                                                                   (camTimeKey - robotPoseKeys[indexRobotPose - 1]) /
                                                                   (double)(robotPoseKeys[indexRobotPose] - robotPoseKeys[indexRobotPose - 1])
                                                                   );
                            // 计算机器人移动距离
                            // For seven-axis robots, R7 changes the camera-to-base matrix for every frame.
                            if (handEyeType == CameraHandEyeType.SevenAxis)
                            {
                                Mat predictedCam1ToBase;
                                if (!TryPredictSevenAxisCam1ToBase(CamParamName, camKey, robotPose.R7, out predictedCam1ToBase))
                                    return;
                                Cam1ToBase.Dispose();
                                Cam1ToBase = predictedCam1ToBase;
                                CamToBase.Dispose();
                                CamToBase = Cam1ToBase * CamToCam1;
                            }
                            if (dictRobotPose.Count > 0)
                            {
                                var last = dictRobotPose.Last();
                                var lastRobotPose = last.Value;

                                PoseD = Math.Sqrt(Math.Pow((robotPose.x - lastRobotPose.x), 2) +
                                    Math.Pow((robotPose.y - lastRobotPose.y), 2) +
                                    Math.Pow((robotPose.z - lastRobotPose.z), 2));
                            }

                            //三维数据添加(机器人坐标)
                            if (handEyeType == CameraHandEyeType.EyeInHand)
                            {
                                //改为添加相机中心的坐标
                                Mat ToolToBase = new Mat();
                                Mat CenterToBase = new Mat();
                                PoseParameters centerInBase = new PoseParameters();
                                Vision.poseToHomMat3d(robotPose.PoseType, robotPose.x, robotPose.y, robotPose.z, robotPose.rx, robotPose.ry, robotPose.rz, ToolToBase.CvPtr);
                                CenterToBase = ToolToBase * Cam1ToTool * CenterToCam1;
                                centerInBase.PoseType = 2;
                                Vision.HomMat3dToPose(centerInBase.PoseType, out double centerX, out double centerY, out double centerZ, out double centerRX, out double centerRY, out double centerRZ, CenterToBase.CvPtr);
                                centerInBase.x = centerX;
                                centerInBase.y = centerY;
                                centerInBase.z = centerZ;
                                centerInBase.rx = centerRX;
                                centerInBase.ry = centerRY;
                                centerInBase.rz = centerRZ;

                                dictCamPose.Add(camTimeKey, centerInBase);

                                ////测试 暂时不显示机器人轨道
                                //_3DShowControl.AddPoint(centerX, centerY, centerZ, 4);

                            }
                            else
                            {
                                //也改为添加相机中心的坐标，但是这里是法兰盘的坐标系
                                PoseParameters BaseInTool = Vision.PoseInv(robotPose);
                                Mat BaseToTool = new Mat();
                                PoseParameters centerInTool = new PoseParameters();
                                Vision.poseToHomMat3d(BaseInTool.PoseType, BaseInTool.x, BaseInTool.y, BaseInTool.z, BaseInTool.rx, BaseInTool.ry, BaseInTool.rz, BaseToTool.CvPtr);
                                Mat CenterToTool = new Mat();
                                Mat centerToBase = Cam1ToBase * CenterToCam1;
                                Vision.HomMat3dToPose(centerInTool.PoseType, out double centerX2, out double centerY2, out double centerZ2, out double centerRX2, out double centerRY2, out double centerRZ2, centerToBase.CvPtr);


                                CenterToTool = BaseToTool * Cam1ToBase * CenterToCam1;
                                centerInTool.PoseType = 2;
                                Vision.HomMat3dToPose(centerInTool.PoseType, out double centerX, out double centerY, out double centerZ, out double centerRX, out double centerRY, out double centerRZ, CenterToTool.CvPtr);
                                centerInTool.x = centerX;
                                centerInTool.y = centerY;
                                centerInTool.z = centerZ;
                                centerInTool.rx = centerRX;
                                centerInTool.ry = centerRY;
                                centerInTool.rz = centerRZ;
                                dictCamPose.Add(camTimeKey, centerInTool);

                                // 暂时不显示机器人轨道
                                //_3DShowControl.AddPoint(centerX, centerY, centerZ, 4);

                            }

                            dictRobotPose.Add(camTimeKey, robotPose);


                            //开始检测
                            Stopwatch stopwatch = new Stopwatch();
                            stopwatch.Start();
                            //for (int i = 0; i < 100; i++)
                            {
                                if (imageSet.轮廓检测)
                                using (Mat xy = Vision.ExtractDetectionPixels(hImage_tmp, camParam, imageSet, imageSet.isUseBaseLine, out Mat expandedPixels))
                                using (expandedPixels)
                                {

                                    // 法兰转动也可能移动传感器中心，由夹角函数判断中心是否有有效投影位移。
                                    if (imageSet.isUseAngleOpt && dictRobotPose.Count > 0)
                                    {
                                        var lastRobotPose = dictRobotPose.Last().Value;
                                        robotAndCamAngle = Vision.GetRobotAndCamAngle(SevenAxisRobotSupport.GetLegacyAngleType(handEyeType), CamToCam1, CenterToCam1, Cam1ToBase, CamToTool, robotPose, lastRobotPose);
                                    }

                                    Mat lightXY = new Mat();
                                    bool singleFrameExistOutline = false;

                                    if (xy.Rows > 0)
                                    {
                                        getOutlineResult = true;

                                        List<double> robotX, robotY, robotZ, colorScale;

                                        ////测试
                                        if (handEyeType == CameraHandEyeType.EyeInHand)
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

                                        int displayIntervalID = 2;

                                        bool displayRangeDefined = cutSet.EndImageIndex > cutSet.StartImageIndex;
                                        if ((!displayRangeDefined || parameterId >= cutSet.StartImageIndex && parameterId <= cutSet.EndImageIndex)
                                            && (parameterId - (displayRangeDefined ? cutSet.StartImageIndex : 0)) % displayIntervalID == 0)
                                        {
                                            colorScale = new List<double>();
                                            //计算显示颜色
                                            for (int i = 0; i < robotZ.Count; i++)
                                            {
                                                double color = ((robotZ[i] - cutSet.ShowColorMin / 1000) / ((cutSet.ShowColorMax - cutSet.ShowColorMin) / 1000));

                                                colorScale.Add(color);
                                            }


                                            _3DShowControl.AddPointCloud(robotX, robotY, robotZ, colorScale);
                                        }


                                        //三维数据添加
                                        dictX.Add(camTimeKey, robotX);
                                        dictY.Add(camTimeKey, robotY);
                                        dictZ.Add(camTimeKey, robotZ);
                                        //}
                                    }

                                    //单帧检测速度测试
                                    if (getOutlineResult)
                                    {
                                        if (lightXY.Rows > 0)
                                        {
                                            singleFrameExistOutline = true;
                                            //单帧检测(使用激光坐标系)
                                            Vision.scalePoint(lightXY, cutSet, 90 - LightInCam.rx, out hXLDCont10mm);

                                            if (imageSet.isUseAngleOpt)
                                            {
                                                //对x方向进行矫正
                                                double scaleX = Vision.GetRobotAndCamAngleScale(robotAndCamAngle);
                                                Mat correctionPoints = new Mat();
                                                correctionPoints = hXLDCont10mm.Clone();

                                                for (int id = 0; id < correctionPoints.Rows; id++)
                                                {
                                                    correctionPoints.At<double>(id, 0) = correctionPoints.At<double>(id, 0) * scaleX;
                                                }

                                                hXLDCont10mm = correctionPoints.Clone();
                                            }
                                            Vision.ApplySizeCorrection(hXLDCont10mm, imageSet);

                                            //如果存在
                                            if (!hXLDCont10mm.Empty())
                                            {
                                                //Vision.singleFrameDetAndResult(hXLDCont10mm, imageSet, ref singleFrameExistGlue, ref resultData, ref bResult, ref outMaxRegion, ref outRegionRectangle2);

                                                //离散滤波
                                                if (imageSet.离散去噪)
                                                {
                                                    Vision.TrajectoryDiscreteFilter(hXLDCont10mm, out hXLDCont10mm3D, imageSet.分段距离 * cutSet.scaleSize, imageSet.成段点数);
                                                }
                                                else
                                                {
                                                    hXLDCont10mm3D = hXLDCont10mm.Clone();
                                                }

                                                //测试
                                                Vision.singleFrameDetAndResult(hXLDCont10mm3D, imageSet, cutSet, ref singleFrameExistGlue, ref resultData, ref bResult, ref outMaxRegion, ref outRegionRectangle2,
                                                    imageSet.isUseGlueRoi ? hXLDCont10mm : null,
                                                    baseLine: Vision.PrepareDetectionBaseLine(hImage_tmp, camParam, hCamPar, LightInCam, imageSet, cutSet,
                                                        xy, expandedPixels, imageSet.isUseAngleOpt ? Vision.GetRobotAndCamAngleScale(robotAndCamAngle) : 1),
                                                    glueRoi: ImageGlueRoiSelection.Create(xy, camParam, imageSet, hImage_tmp.Cols, hImage_tmp.Rows));
                                                //计算涂胶体积
                                                V = resultData.glueArea * PoseD;
                                            }
                                        }
                                    }


                                }



                            }
                            stopwatch.Stop();
                            //结束检测
                            TimeSpan elapsedTime = stopwatch.Elapsed;
                            double useTime = elapsedTime.TotalMilliseconds;



                        }
                    }



                })));

                    Thread.Sleep(10);
                }
            }

            Task.Run((Action)(() =>
            {
                foreach (var item in tasks.Values)
                {
                    while (!item.IsCompleted)
                    {
                        Thread.Sleep(10);
                    }
                }
                _3DShowControl.RefreshOFF();
                _3DShowControl.RefreshPoints();

                if (isSavePointCloud)
                {
                    //保存机器人每张图的位姿数据
                    foreach (var camKey_tmp in CamCenter3DPoseDict.Keys)
                    {
                        for (int i = 0; i < CamCenter3DPoseDict[camKey_tmp].Count; i++)
                        {
                            using (FileStream stream = new FileStream($"{camKey_tmp}_{(i + 1).ToString()}_robotPoseValues.xml", FileMode.Create))
                            {
                                //转化
                                List<double[]>  pose3D = new List<double[]>();
                                foreach (var poseKey in CamCenter3DPoseDict[camKey_tmp][i].Values.ToArray())
                                {
                                    pose3D.Add(new double[] { poseKey.x, poseKey.y, poseKey.z, poseKey.rx, poseKey.ry, poseKey.rz, poseKey.PoseType });
                                }
                                new XmlSerializer(pose3D.GetType()).Serialize(stream, pose3D);
                            }
                        }
                    }
                    //保存测试点云数据
                    foreach (var camKey_tmp in Point3DXsDict.Keys)
                    {
                        for (int i = 0; i < Point3DXsDict[camKey_tmp].Count; i++)
                        {
                            foreach (var imageKey in Point3DXsDict[camKey_tmp][i].Keys)
                            {
                                for (int j = 0; j < Point3DXsDict[camKey_tmp][i][imageKey].Count(); j++)
                                {
                                    pointsSave.Add(new double[] { Point3DXsDict[camKey_tmp][i][imageKey][j], Point3DYsDict[camKey_tmp][i][imageKey][j], Point3DZsDict[camKey_tmp][i][imageKey][j] });
                                }

                            }


                        }
                    }

                    string fPath = "pointCloud.xml";
                    XmlSerializer xml = new XmlSerializer(pointsSave.GetType());
                    using (FileStream stream = new FileStream(fPath, FileMode.Create))
                    {
                        xml.Serialize(stream, pointsSave);
                    }
                }


            }));


        }

        /// <summary>按映射后图片的实际时间戳定位已提取点云，执行三维切片检测并显示该切片的结果。</summary>
        /// <param name="sender">三维检测按钮，不读取其状态。</param>
        /// <param name="e">点击事件，不修改事件标记。</param>
        /// <remarks>UI 线程调用；没有对应采集图片时不执行，沿用既有检测和结果显示流程。</remarks>
        private void runButton_Click(object sender, RoutedEventArgs e)
        {
            if (!TryGetCurrentCameraHandEyeType(out CameraHandEyeType handEyeType)
                || !ValidateCurrentCameraRobotPoseFormat(handEyeType))
            {
                return;
            }

            camKey = null;

            if (cutSetListBox.SelectedIndex >= 0 && selectCamListBox.SelectedIndex >= 0 && selectPictureListBox.SelectedIndex >= 0)
            {
                try
                {
                    outMaxRegion = new Mat();
                    outRegionRectangle2 = new Mat();
                    hXLDCont10mm3D = new Mat();
                    resultData = new Data();
                    bResult = new BResult();


                    camKey = $"Cam{selectCamListBox.SelectedIndex + 1}";
                    int actualImageId = GetAlignedImageId(cutSetListBox.SelectedIndex, selectCamListBox.SelectedIndex, selectPictureListBox.SelectedIndex);
                    if (actualImageId >= 0)
                    {
                        List<string> camKeyList = new List<string> { "Cam1", "Cam2", "Cam3", "Cam4" };

                        string camKey_tmp = "Cam1";
                        int indexImageCut = cutSetListBox.SelectedIndex;
                        int indexImage = selectPictureListBox.SelectedIndex;
                        var cutSet = set.CutSets[indexImageCut];
                        List<bool> camEnableList = new List<bool> { cutSet.CamEnabled[0], cutSet.CamEnabled[1], cutSet.CamEnabled[2], cutSet.CamEnabled[3] };
                        //相机循环
                        foreach (var item in camKeyList)
                        {
                            //判断是否启用相机
                            bool CamEnabled = item == "Cam1" ? cutSet.CamEnabled[0]  :
                                    item == "Cam2" ? cutSet.CamEnabled[1] :
                                    item == "Cam3" ? cutSet.CamEnabled[2] :
                                    cutSet.CamEnabled[3];

                            if (CamEnabled)
                            {
                                camKey_tmp = item;
                                break;
                            }
                        }
                        long[] imageKeyList = Robot3DPoseDict[camKey_tmp][indexImageCut].Keys.ToArray();
                        int referenceCameraIndex = int.Parse(camKey_tmp.Substring(3)) - 1;
                        int referenceImageId = GetAlignedImageId(indexImageCut, referenceCameraIndex, indexImage);
                        if (referenceImageId < 0) return;
                        indexImage = Array.IndexOf(imageKeyList, GetActualImageKeys(indexImageCut, referenceCameraIndex)[referenceImageId]);
                        if (indexImage < 0) return;
                        Mat cloudList = new Mat(), poseList = new Mat();
                        poseList = Mat.Zeros(Robot3DPoseDict[camKey_tmp][indexImageCut].Values.Count, 6, MatType.CV_64FC1);
                        int id = 0;
                        foreach (var poseKey in Robot3DPoseDict[camKey_tmp][indexImageCut].Values)
                        {
                            poseList.At<Double>(id, 0) = poseKey.x;
                            poseList.At<Double>(id, 1) = poseKey.y;
                            poseList.At<Double>(id, 2) = poseKey.z;
                            poseList.At<Double>(id, 3) = poseKey.rx;
                            poseList.At<Double>(id, 4) = poseKey.ry;
                            poseList.At<Double>(id, 5) = poseKey.rz;
                            id++;
                        }
                        //3d 点云格式转换
                        int pointCount = 0;
                        int camId = 0;
                        foreach (var item in camEnableList)
                        {
                            if (item)
                            {

                                foreach (var imageKey_tmp in Point3DXsDict[camKeyList[camId]][indexImageCut].Keys)
                                {
                                    pointCount += Point3DXsDict[camKeyList[camId]][indexImageCut][imageKey_tmp].Count();
                                }
                            }
                            camId++;
                        }
                        cloudList = Mat.Zeros(pointCount, 3, MatType.CV_64FC1);
                        id = 0;
                        camId = 0;
                        foreach (var item in camEnableList)
                        {
                            if (item)
                            {
                                foreach (var imageKey_tmp in Point3DXsDict[camKeyList[camId]][indexImageCut].Keys)
                                {
                                    for (int j = 0; j < Point3DXsDict[camKeyList[camId]][indexImageCut][imageKey_tmp].Count; j++)
                                    {
                                        double x = Point3DXsDict[camKeyList[camId]][indexImageCut][imageKey_tmp][j];
                                        double y = Point3DYsDict[camKeyList[camId]][indexImageCut][imageKey_tmp][j];
                                        double z = Point3DZsDict[camKeyList[camId]][indexImageCut][imageKey_tmp][j];

                                        cloudList.At<Double>(id, 0) = x;
                                        cloudList.At<Double>(id, 1) = y;
                                        cloudList.At<Double>(id, 2) = z;

                                        id++;
                                    }

                                }
                            }
                            camId++;
                        }



                        //Mat[] imgList = new Mat[poseList.Rows];
                        //IntPtr[] imgsPtr = new IntPtr[imgList.Length];
                        //for (int i = 0; i < imgList.Length; i++)
                        //{
                        //    imgList[i] = new Mat();
                        //    imgsPtr[i] = imgList[i].CvPtr;
                        //}
                        Mat imgCut = new Mat();
                        Vision.pointCloudCutSingle(cloudList.CvPtr, poseList.CvPtr, indexImage, Vision.xSize, Vision.ySize, Vision.zSize, cutSet.scaleSize * 1000, Vision.offset_z, imgCut.CvPtr);

                        //Mat[] imgList = new Mat[poseList.Rows];
                        //IntPtr[] imgsPtr = new IntPtr[imgList.Length];
                        //for (int i = 0; i < imgList.Length; i++)
                        //{
                        //    imgList[i] = new Mat();
                        //    imgsPtr[i] = imgList[i].CvPtr;
                        //}
                        //Vision.pointCloudCutAll(cloudList.CvPtr, poseList.CvPtr, Vision.xSize, Vision.ySize, Vision.zSize, Vision.scaleSize * 1000, Vision.offset_z, imgsPtr);
                        //Mat imgCut = imgList[indexImage];

                        var imageKey = imageKeyList[indexImage];
                        //需要判断图片是否为空，来判断是否有结果
                        if (!imgCut.Empty())
                        {
                            Mat thinn = new Mat();
                            Mat points = new Mat();
                            Vision.thinning3d(imgCut.CvPtr, thinn.CvPtr, points.CvPtr);

                            //Cv2.NamedWindow("thinn", WindowFlags.Normal);
                            //Cv2.ImShow("thinn", thinn);
                            //Cv2.WaitKey(0);
                            //Cv2.DestroyAllWindows();
                            Console.WriteLine($"imgList[indexImage] count:{imgCut.Rows}");
                            Console.WriteLine($"points count:{points.Rows}");

                            //Vision.showMatPoint(imgList[indexImage], "origin");
                            //Vision.showMatPoint(points, "thinn");

                            //需要判断图片是否为空，来判断是否有结果
                            if (!thinn.Empty())
                            {
                                //检测
                                bool singleFrameExistGlue = false;


                                //离散滤波
                                if (imageSet.离散去噪)
                                {
                                    Vision.TrajectoryDiscreteFilter(points, out hXLDCont10mm3D, imageSet.分段距离 * cutSet.scaleSize, imageSet.成段点数);
                                }
             else if (handEyeType == CameraHandEyeType.EyeToHand || handEyeType == CameraHandEyeType.SevenAxis)
                                {
                                    hXLDCont10mm3D = points.Clone();
                                }

                                Vision.singleFrameDetAndResult(points, imageSet, cutSet, ref singleFrameExistGlue, ref resultData, ref bResult, ref outMaxRegion, ref outRegionRectangle2);


                            }
                        }

                        //结果显示

                        Dispatcher.Invoke(ShowPreparedGlueResult);

                    }
                }
                catch (Exception ex)
                {

                }
            }

        }
        bool isSavePointCloud = false;
        private void saveCloudPointCheck_Checked(object sender, RoutedEventArgs e)
        {
            isSavePointCloud = (bool)saveCloudPointCheck.IsChecked;
        }

        /// <summary>执行三维涂胶单帧检测。手动点击时，融合段按在线规则选择单路或双路；其他调用计算并显示当前相机的结果。</summary>
        /// <param name="sender">手动点击时为单帧检测按钮，自动试检和范围矫正调用时可为空。</param>
        /// <param name="e">单击事件，不修改事件状态。</param>
        /// <remarks>在 UI 线程读取当前帧参数并显示结果。单路检测的胶轮廓和基准点来自一次联合提取；手动检测融合段时以 Cam1 时间对齐的帧为起点。</remarks>
        private void runButton_Click2(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(sender, runButton) && cutSet?.UseLaserSectionFusion == true)
            {
                if (isAuto || isCorrectingRange) return;
                ShowFusionInspectionResult();
                return;
            }
            if (hImage == null || hImage.IsDisposed || hImage.Empty())
            {
                if (!isAuto)
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoImage);

                }

                return;
            }
            if (cutSet == null && imageSet == null)
            {
                if (!isAuto)
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoDetectionParameters);

                }
                return;
            }
            if (currentRobotPose == null )
            {
                if (!isAuto)
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessRobotPose);

                }
                return;
            }

            outMaxRegion = new Mat();
            outRegionRectangle2 = new Mat();
            hXLDCont10mm3D = new Mat();

            //// 计算机器人移动距离
            //double PoseD = 0;

            //if (currentRobotPose != null && lastRobotPose != null)
            //{
            //    PoseD  = Math.Sqrt(Math.Pow((currentRobotPose.x - lastRobotPose.x), 2) +
            //    Math.Pow((currentRobotPose.y - lastRobotPose.y), 2) +
            //    Math.Pow((currentRobotPose.z - lastRobotPose.z), 2));
            //    if (PoseD == 0)
            //    {
            //        if (!isAuto)
            //        {
            //            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.DistIsZero);

            //        }
            //        return;
            //    }
            //}

            Mat Cam1ToTool = new Mat();
            Mat Cam1ToBase = new Mat();
            Mat CamToTool = new Mat();
            Mat CamToBase = new Mat();
            if (CamParamName == null || camKey == null
             || !Params.Param.TryGetValue(CamParamName, out var camParams) || !camParams.TryGetValue(camKey, out var camParam)
             || !Params.CamPar.TryGetValue(CamParamName, out var hCamPars) || !hCamPars.TryGetValue(camKey, out var hCamPar)
             || !Params.LightInCam.TryGetValue(CamParamName, out var LightInCams) || !LightInCams.TryGetValue(camKey, out var LightInCam)
             || !Params.LightToCam.TryGetValue(CamParamName, out var LightToCams) || !LightToCams.TryGetValue(camKey, out var LightToCam)
             || !Params.CamToCam1.TryGetValue(CamParamName, out var CamToCam1s) || !CamToCam1s.TryGetValue(camKey, out var CamToCam1)
             || !Params.CenterToCam1.TryGetValue(CamParamName, out var CenterToCam1s) || !CenterToCam1s.TryGetValue(camKey, out var CenterToCam1))

             {
                 System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoCameraParameters);
                 return;
             }

            if (!TryGetCurrentCameraHandEyeType(out CameraHandEyeType handEyeType)
                || !ValidateCurrentCameraRobotPoseFormat(handEyeType))
            {
                return;
            }

            //根据情况提取手眼标定参数
            if (handEyeType == CameraHandEyeType.EyeInHand)
            {
                if (!Params.Cam1ToTool.TryGetValue(CamParamName, out var CamToTools) || !CamToTools.TryGetValue(camKey, out Cam1ToTool))
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara + $":Cam1ToTool");
                    return;
                }
                Cam1ToTool = Params.Cam1ToTool[CamParamName][camKey];
                CamToTool = Cam1ToTool * CamToCam1;
            }
             else if (handEyeType == CameraHandEyeType.EyeToHand)
            {
                if (!Params.Cam1ToBase.TryGetValue(CamParamName, out var Cam1ToBases) || !Cam1ToBases.TryGetValue(camKey, out Cam1ToBase))
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.LessCamPara + $":Cam1ToBase");
                    return;
                }
                //眼在手外，求Cam1ToTool,需要机器人pose才可以完成转换
                Cam1ToBase = Params.Cam1ToBase[CamParamName][camKey];
                CamToBase = Cam1ToBase * CamToCam1;

            }

            // 结果保存变量
            bool getOutlineResult = false;

            //清空3d界面
            _3DShowControl.ClearPointCloud();

            //Dictionary<string, Task> tasks = new Dictionary<string, Task>();
            //开始检测
            if (handEyeType == CameraHandEyeType.SevenAxis)
            {
                if (!TryPredictSevenAxisCam1ToBase(CamParamName, camKey, currentRobotPose.R7, out Cam1ToBase))
                    return;
                CamToBase = Cam1ToBase * CamToCam1;
            }
            Stopwatch stopwatch = new Stopwatch();
            stopwatch.Start();

            for (int i = 0; i < 1; i++)
            {
                if (imageSet.轮廓检测)
                using (Mat xy = Vision.ExtractDetectionPixels(hImage, camParam, imageSet, imageSet.isUseBaseLine, out Mat expandedPixels))
                using (expandedPixels)
                {
                    Mat lightXY = new Mat();

                    bool singleFrameExistOutline = false;
                    bool singleFrameExistGlue = false;


                    ////添加
                    //Vision.printPoint(xy, "xy");

                    if (xy.Rows > 0)
                    {
                        getOutlineResult = true;
                        //坐标转换
                        //Wpf_Replace_halcon.PoseParameters robotPose = new PoseParameters();
                        List<double> robotX, robotY, robotZ;



                        if (handEyeType == CameraHandEyeType.EyeInHand)
                        {
                            Vision.pointTransform2CamAndRobot(xy, hCamPar, LightInCam, LightToCam, CamToTool,
                        currentRobotPose, out lightXY, out robotX, out robotY, out robotZ);
                        }
                        else
                        {
                            //搞个robot的逆pose，后面再专门打包个算法搞逆pose
                            PoseParameters BaseInTool = Vision.PoseInv(currentRobotPose);
                            Vision.pointTransform2CamAndRobot(xy, hCamPar, LightInCam, LightToCam, CamToBase,
                                BaseInTool, out lightXY, out robotX, out robotY, out robotZ);
                        }



                    }

                    //单帧检测速度测试
                    if (getOutlineResult)
                    {
                        if (imageSet._3DGlueDet)
                        {
                             if (lightXY.Rows > 0)
                            {
                                singleFrameExistOutline = true;
                                //单帧检测(使用激光坐标系)
                                Vision.scalePoint(lightXY, cutSet, 90 - LightInCam.rx, out hXLDCont10mm);
                                //Vision.showMatPoint(lightXY, "lightXY");

                                ////添加

                                //Console.WriteLine($"lightXY:\r\n");

                                //for (int i = 0; i < lightXY.Rows; i++)
                                //{
                                //    Console.WriteLine($"x:{lightXY.At<double>(i,0)}");
                                //    Console.WriteLine($"y:{lightXY.At<double>(i, 1)},\r\n");

                                //}



                                if (imageSet.isUseAngleOpt)
                                {
                                    //涂胶角度优化
                                    //对x方向进行矫正
                                    double scaleX = Vision.GetRobotAndCamAngleScale(robotAndCamAngle);
                                    Mat correctionPoints = new Mat();
                                    correctionPoints = hXLDCont10mm.Clone();

                                    for (int id = 0; id < correctionPoints.Rows; id++)
                                    {
                                        correctionPoints.At<double>(id, 0) = correctionPoints.At<double>(id, 0) * scaleX;
                                    }

                                    hXLDCont10mm = correctionPoints.Clone();
                                }


                                Vision.ApplySizeCorrection(hXLDCont10mm, imageSet);

                                //Vision.showMatPoint(hXLDCont10mm, "hXLDCont10mm");
                                ////添加
                                //Vision.printPoint(hXLDCont10mm, "hXLDCont10mm");

                                //Console.WriteLine($"hXLDCont10mm:\r\n");

                                //for (int i = 0; i < hXLDCont10mm.Rows; i++)
                                //{
                                //    Console.WriteLine($"x:{hXLDCont10mm.At<double>(i, 0)}");
                                //    Console.WriteLine($"y:{hXLDCont10mm.At<double>(i, 1)},\r\n");

                                //}

                                //如果存在
                                if (!hXLDCont10mm.Empty())
                                {
                                    //Vision.singleFrameDetAndResult(hXLDCont10mm, imageSet, ref singleFrameExistGlue, ref resultData, ref bResult, ref outMaxRegion, ref outRegionRectangle2);

                                    //离散滤波
                                    if (imageSet.离散去噪)
                                    {
                                        Vision.TrajectoryDiscreteFilter(hXLDCont10mm, out hXLDCont10mm3D, imageSet.分段距离 * cutSet.scaleSize, imageSet.成段点数);
                                    }
                                    else
                                    {
                                        hXLDCont10mm3D = hXLDCont10mm.Clone();
                                    }
                                
                                    // 气泡检测使用修正后的 hXLDCont10mm 原始点，胶水检测仍使用离散滤波后的点。
                                    Vision.singleFrameDetAndResult(hXLDCont10mm3D, imageSet, cutSet, ref singleFrameExistGlue, ref resultData, ref bResult, ref outMaxRegion, ref outRegionRectangle2, hXLDCont10mm,
                                        baseLine: Vision.PrepareDetectionBaseLine(hImage, camParam, hCamPar, LightInCam, imageSet, cutSet,
                                            xy, expandedPixels, imageSet.isUseAngleOpt ? Vision.GetRobotAndCamAngleScale(robotAndCamAngle) : 1),
                                        glueRoi: ImageGlueRoiSelection.Create(xy, camParam, imageSet, hImage.Cols, hImage.Rows));
                               
                                   
                                }
                            }
                        }
                       
                    }
                }

            }

            int imageID = selectPictureListBox.SelectedIndex;
            //胶长检测
            if (cutSet.glueLenthDetEnable && getOutlineResult)
            {
                
                if (resultData.glueWidth> cutSet.glueWidthThre && imageID> cutSet.glueStartID && imageID<cutSet.glueEndID)
                {
                    if (glueLenthResultStartID == -1)
                    {
                        glueLenthResultStartID = imageID;
                        glueLenthResultStartPose = currentRobotPose;

                    }
                    glueLenthResultEndID = imageID;
                    glueLenthResultEndPose = currentRobotPose;
                }
            }



            stopwatch.Stop();
            //结束检测
            TimeSpan elapsedTime = stopwatch.Elapsed;
            double useTime = elapsedTime.TotalMilliseconds;
            runTimeLabel.Content = $"{elapsedTime.TotalMilliseconds:F3} ms";

            if (imageSet.轮廓检测)
            {
                if (getOutlineResult)
                {
                    ShowPreparedGlueResult();


                }
            }

        }

       

        /// <summary>
        /// 使用同一组实测尺寸逐位置矫正。融合段用当帧投影截面试算并同步全部相机，其他段只矫正当前相机。
        /// 保持列表选中项，后台试算后在 UI 线程提交，选中位置成功时刷新对应结果。
        /// </summary>
        /// <param name="sender">范围矫正按钮，不读取其状态。</param>
        /// <param name="e">点击事件，不修改事件标记。</param>
        /// <remarks>范围采用参数 ID，原图与前一帧采用实际图片 ID；执行期间锁定设置及数据源。</remarks>
        private async void correctionRangeButton_Click(object sender, RoutedEventArgs e)
        {
            if (isCorrectingRange || cutSet == null || cutSet.isCoefficientSharing)
                return;

            if (!double.TryParse(actualGlueHeightNumericUpDown.Text, out double actualHeight)
                || !IsPositiveCorrectionValue(actualHeight))
            {
                System.Windows.Forms.MessageBox.Show(string.Format(_3DLaserGlueInspection.Resources.LanguageDict.ActualCorrectionValueInvalid,
                    _3DLaserGlueInspection.Resources.LanguageDict.ActuallyGlueHeight));
                return;
            }

            int cutIndex = cutSetListBox.SelectedIndex;
            int cameraIndex = selectCamListBox.SelectedIndex;
            string cameraKey = $"Cam{cameraIndex + 1}";
            bool fusion = cutSet.UseLaserSectionFusion;
            SynchronizedList<long> imageKeys = null;
            Dictionary<long, Mat> cameraImages = null;
            if (cutIndex < 0 || cameraIndex < 0 || cameraIndex >= cutSet.imageSet.Count
                || ImageKeys.Count <= cutIndex || Images.Count <= cutIndex
                || (!fusion && (!ImageKeys[cutIndex].TryGetValue(cameraKey, out imageKeys)
                    || !Images[cutIndex].TryGetValue(cameraKey, out cameraImages) || imageKeys.Count == 0)))
            {
                System.Windows.Forms.MessageBox.Show("当前检测段、当前相机没有可矫正的图片数据。");
                return;
            }
            if (!TryGetCurrentCameraHandEyeType(out CameraHandEyeType handEyeType)
                || !ValidateCurrentCameraRobotPoseFormat(handEyeType))
                return;

            // WindowCopy 与现有范围复制功能一致：图像 ID 从 0 开始，起始和终止 ID 都包含在内。
            int maxImageId = cutSet.ImageNum - 1;
            if (maxImageId < 0)
            {
                System.Windows.Forms.MessageBox.Show("当前检测段没有配置图像数量。");
                return;
            }
            int defaultImageId = Math.Min(Math.Max(0, selectPictureListBox.SelectedIndex), maxImageId);
            var rangeWindow = new WindowCopy(defaultImageId, maxImageId)
            {
                Owner = this,
                Title = "局部图片矫正"
            };
            if (rangeWindow.ShowDialog() != true)
                return;

            int startId = rangeWindow.startID;
            int endId = rangeWindow.endID;
            // WindowCopy 当前未限制输入上界，执行前明确校验，避免悄悄改动用户选择的范围。
            if (startId < 0 || endId > maxImageId || startId > endId)
            {
                System.Windows.Forms.MessageBox.Show($"图像 ID 必须在 0～{maxImageId} 之间，且起始 ID 不能大于终止 ID。");
                return;
            }
            int selectedImageCount = endId - startId + 1;

            // 拖动直接更新本图的 RectData；只读取对应帧的参数，避免残留界面框写入其他帧。
            // 后续每张仅在独立副本上计算，复检有效后才提交。
            var frameParameters = cutSet.imageSet[cameraIndex];
            // 在 UI 线程按每张图片的检测方式取真实胶宽，允许同一范围混合整胶、左侧和右侧。
            var actualWidths = new Dictionary<int, double>();
            var fusionWidths = ReadActualCorrectionWidths();
            try
            {
                if (fusion)
                    SaveOriginalImageRegions(true);
                else
                    for (int index = startId; index <= endId; index++)
                        if (index < frameParameters.Count && frameParameters[index] != null)
                            actualWidths[index] = GetActualCorrectionWidth(frameParameters[index]);
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(ex.Message);
                return;
            }
            var failures = new List<string>();
            int successCount = 0;
            int relaxedCount = 0;
            bool refreshFusionResult = false;
            isCorrectingRange = true;
            visionSettingsGrid.IsEnabled = false;
            correctionRangeStatusText.Text = $"0 / {selectedImageCount}";
            try
            {
                for (int index = startId; index <= endId; index++)
                {
                    if (fusion)
                    {
                        var trial = await Task.Run(() => CalibrateFusionFrame(cutSet, cutIndex, index, fusionWidths, actualHeight));
                        using (trial.Outcome)
                        {
                            if (trial.Outcome.Error != null)
                                failures.Add($"图像 ID {index}：{trial.Outcome.Error}");
                            else
                            {
                                SetFusionCorrectionMatrix(cutSet, index, index, trial.Matrix);
                                successCount++;
                                if (trial.Outcome.UsedRelaxedTolerance) relaxedCount++;
                                isAlter = true;
                                refreshFusionResult |= index == selectPictureListBox.SelectedIndex;
                            }
                        }
                        correctionRangeStatusText.Text = $"{index - startId + 1} / {selectedImageCount}";
                        continue;
                    }
                    int actualImageId = GetAlignedImageId(cutIndex, cameraIndex, index);
                    if (actualImageId < 0)
                    {
                        failures.Add($"图像 ID {index}：没有采集图像。");
                    }
                    else if (index >= frameParameters.Count || frameParameters[index] == null)
                    {
                        failures.Add($"图像 ID {index}：没有对应的图像参数。");
                    }
                    else if (!cameraImages.TryGetValue(imageKeys[actualImageId], out Mat frameImage) || frameImage == null || frameImage.Empty())
                    {
                        failures.Add($"图像 ID {index}：图像为空。");
                    }
                    else
                    {
                        long imageKey = imageKeys[actualImageId];
                        ImageSet original = frameParameters[index];
                        ImageSet candidate = original.Clone();
                        // 在副本上校准；矩阵和外接旋转矩形通过尺寸复检后才提交。
                        // 运动方向仍使用原图像序列的前一帧，不能把所选起始 ID 当成第一帧。
                        long? previousKey = actualImageId > 0 ? (long?)imageKeys[actualImageId - 1] : null;

                        // 串行执行原生算法，后台计算使界面能持续显示进度。
                        using (CorrectionFrameResult outcome = await Task.Run(() => CorrectCalibrationFrame(
                            frameImage, candidate, cameraKey, imageKey, previousKey, handEyeType, actualWidths[index], actualHeight)))
                        {
                            if (outcome.Error != null)
                            {
                                failures.Add($"图像 ID {index}：{outcome.Error}");
                            }
                            else
                            {
                                CommitCorrectionParameters(original, candidate);
                                successCount++;
                                if (outcome.UsedRelaxedTolerance)
                                    relaxedCount++;
                                isAlter = true;

                                // 只刷新原来选中的图片，避免切图事件触发额外检测。
                                if (index == selectPictureListBox.SelectedIndex)
                                    ShowCorrectionFrameResult(outcome, original);
                            }
                        }
                    }
                    correctionRangeStatusText.Text = $"{index - startId + 1} / {selectedImageCount}";
                }
            }
            catch (Exception ex)
            {
                failures.Add("局部图片矫正中断：" + ex.Message);
            }
            finally
            {
                isCorrectingRange = false;
                visionSettingsGrid.IsEnabled = true;
                correctionRangeStatusText.Text = $"成功 {successCount} / 失败 {failures.Count}";
            }

            if (refreshFusionResult) ShowFusionInspectionResult();
            string summary = $"局部图片矫正完成（图像 ID {startId}～{endId}）：成功 {successCount} 张，失败 {failures.Count} 项。";
            if (relaxedCount > 0)
                summary += $"\r\n其中 {relaxedCount} 张按放宽精度 ±{CorrectionRelaxedSizeTolerance:F2} mm 通过。";
            if (failures.Count > 0)
                summary += "\r\n失败图片保留原系数和原检测框：\r\n" + string.Join("\r\n", failures);
            System.Windows.Forms.MessageBox.Show(summary);
        }

        /// <summary>一帧的临时检测结果，原生 Mat 在提交/显示后统一释放。</summary>
        private sealed class CorrectionFrameResult : IDisposable
        {
            public string Error;
            public bool UsedRelaxedTolerance;
            public double MotionAngle;
            public Mat CorrectedContour;
            public Mat DetectionContour;
            public Mat MaxRegion = new Mat();
            public Mat Rectangle = new Mat();
            public Data Measurement = new Data();
            public BResult Inspection = new BResult();

            public void Dispose()
            {
                CorrectedContour?.Dispose();
                DetectionContour?.Dispose();
                MaxRegion?.Dispose();
                Rectangle?.Dispose();
            }
        }

        /// <summary>从原图提取完整轮廓及固定蓝框点索引，迭代矫正候选参数并复检，失败返回中文原因。</summary>
        /// <param name="frameImage">当前帧原图，调用期间须有效，不由本方法释放。</param>
        /// <param name="candidate">可修改的候选参数；成功后保存本帧矫正矩阵。</param>
        /// <param name="cameraKey">当前相机键，用于查找标定及位姿配置。</param>
        /// <param name="imageKey">当前图片采集时间戳键。</param>
        /// <param name="previousKey">可为空的上一张图片键，用于运动夹角计算。</param>
        /// <param name="handEyeType">相机手眼类型，决定机器人坐标转换方式。</param>
        /// <param name="actualWidth">目标实测胶宽，单位为毫米，须为有效正数。</param>
        /// <param name="actualHeight">目标实测胶高，单位为毫米，须为有效正数。</param>
        /// <returns>持有复检轮廓和区域的结果，调用方负责释放；失败时 Error 非空。</returns>
        /// <remarks>调用期间窗口参数须锁定；本方法释放原始临时轮廓，返回结果由调用方持有。</remarks>
        private CorrectionFrameResult CorrectCalibrationFrame(Mat frameImage, ImageSet candidate,
            string cameraKey, long imageKey, long? previousKey, CameraHandEyeType handEyeType,
            double actualWidth, double actualHeight)
        {
            Mat originalContour = null;
            CorrectionFrameResult verified = null;
            try
            {
                candidate.GetSizeCorrectionMatrix().Validate();
                originalContour = GetCorrectionContour(frameImage, candidate, cameraKey, imageKey,
                    previousKey, handEyeType, out double motionAngle, out BaseLineResult baseLine, out ImageGlueRoiSelection glueRoi);
                verified = CalibrateCorrectionContourWithRoi(originalContour, candidate, actualWidth, actualHeight, baseLine, glueRoi);
                verified.MotionAngle = motionAngle;
                return verified;
            }
            catch (Exception ex)
            {
                verified?.Dispose();
                return new CorrectionFrameResult { Error = ex.Message };
            }
            finally
            {
                originalContour?.Dispose();
            }
        }

        private const double CorrectionSizeTolerance = 0.005; // mm，与界面两位小数的显示精度一致。
        private const double CorrectionRelaxedSizeTolerance = 0.05; // 严格迭代不能继续改善时的最大可接受误差。

        /// <summary>按现有轮廓调用入口执行尺寸矫正；启用原图蓝框的业务流程应使用携带点索引的入口。</summary>
        /// <param name="originalContour">未乘尺寸矫正矩阵的完整轮廓，由调用方持有。</param>
        /// <param name="candidate">成功时接收矫正矩阵的候选图片参数。</param>
        /// <param name="actualWidth">目标胶宽，单位为毫米，须为正数。</param>
        /// <param name="actualHeight">目标胶高，单位为毫米，须为正数。</param>
        /// <param name="baseLine">可为空的尺寸矫正前物理基准线。</param>
        /// <returns>复检结果，调用方负责释放；失败异常沿用带索引入口的行为。</returns>
        private CorrectionFrameResult CalibrateCorrectionContour(Mat originalContour, ImageSet candidate,
            double actualWidth, double actualHeight, BaseLineResult baseLine = null)
        {
            return CalibrateCorrectionContourWithRoi(originalContour, candidate, actualWidth, actualHeight, baseLine, null);
        }

        /// <summary>以同一完整轮廓、基准线和蓝框点索引迭代尺寸矩阵，回退无效试探，成功后提交候选参数。</summary>
        /// <param name="originalContour">未乘尺寸矫正矩阵的完整轮廓，不修改或释放。</param>
        /// <param name="candidate">接收成功矫正矩阵的候选图片配置；失败时不提交。</param>
        /// <param name="actualWidth">目标实测胶宽，单位为毫米，须为正数。</param>
        /// <param name="actualHeight">目标实测胶高，单位为毫米，须为正数。</param>
        /// <param name="baseLine">尺寸矫正前的物理基准线，旧轮廓坐标模式可为空。</param>
        /// <param name="glueRoi">当前原图蓝框的固定点索引，关闭独立检测时可为空。</param>
        /// <returns>达到允许误差的复检结果，调用方负责释放其 Mat 资源。</returns>
        /// <exception cref="InvalidOperationException">初始检测无效，或迭代后仍不能满足尺寸误差要求。</exception>
        /// <remarks>调用期间参数和原始轮廓不得并发修改；所有试算临时 Mat 在拒绝或异常时释放。</remarks>
        private CorrectionFrameResult CalibrateCorrectionContourWithRoi(Mat originalContour, ImageSet candidate,
            double actualWidth, double actualHeight, BaseLineResult baseLine, ImageGlueRoiSelection glueRoi)
        {
            // 始终从本次校准前的框生成外接矩形，避免多次近似不断扩大选点范围。
            ImageSet reference = candidate.Clone();
            ImageSet currentParameters = candidate.Clone();
            CorrectionFrameResult current = null;
            string lastRejection = null;
            try
            {
                // 初始检测失败不能靠调整比例补救，明确区分它和矩阵调整后的失败。
                try
                {
                    current = DetectCorrectionContourWithRoi(originalContour, currentParameters, baseLine, glueRoi);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("矫正前检测失败：" + ex.Message, ex);
                }
                for (int iteration = 0; iteration <= 20; iteration++)
                {
                    Data measurement = current.Measurement;
                    if (!IsFiniteCorrectionValue(measurement.glueWidthAngle))
                        throw new InvalidOperationException("没有有效的胶宽检测方向，请重新检测。");
                    double error = GetCorrectionSizeError(measurement, actualWidth, actualHeight);
                    if (error <= CorrectionSizeTolerance)
                    {
                        CorrectionFrameResult verified = AcceptCorrectionCalibration(candidate, currentParameters, current, false);
                        current = null;
                        return verified;
                    }
                    if (iteration == 20)
                        break;

                    bool improved = false;
                    // 全量调整可能跨过高度/离散筛选阈值。拒绝失效或变差的试探，再逐次减半步长。
                    for (int backtrack = 0; backtrack < 6; backtrack++)
                    {
                        CorrectionFrameResult trial = null;
                        try
                        {
                            double step = Math.Pow(0.5, backtrack);
                            SizeCorrectionMatrix increment = SizeCorrectionMatrix.AlongMeasurementAxes(
                                Math.Pow(actualWidth / measurement.glueWidth, step),
                                Math.Pow(actualHeight / measurement.glueHeight, step),
                                measurement.glueWidthAngle, measurement.column, measurement.row);
                            ImageSet trialParameters = currentParameters.Clone();
                            ApplyCorrectionMatrix(trialParameters,
                                currentParameters.GetSizeCorrectionMatrix().Then(increment), reference);
                            trial = DetectCorrectionContourWithRoi(originalContour, trialParameters, baseLine, glueRoi);
                            double trialError = GetCorrectionSizeError(trial.Measurement, actualWidth, actualHeight);
                            if (trialError + 1e-8 < error)
                            {
                                current.Dispose();
                                current = trial;
                                trial = null;
                                currentParameters = trialParameters;
                                improved = true;
                                lastRejection = null;
                                break;
                            }
                            lastRejection = "缩小调整步长后，尺寸误差仍未改善。";
                        }
                        catch (Exception ex)
                        {
                            lastRejection = "调整后检测失败：" + ex.Message;
                        }
                        finally
                        {
                            trial?.Dispose();
                        }
                    }
                    if (!improved)
                        break;
                }
                Data best = current.Measurement;
                if (GetCorrectionSizeError(best, actualWidth, actualHeight) <= CorrectionRelaxedSizeTolerance)
                {
                    CorrectionFrameResult verified = AcceptCorrectionCalibration(candidate, currentParameters, current, true);
                    current = null;
                    return verified;
                }
                string message = $"矫正复检未达到可接受精度（优先 ±{CorrectionSizeTolerance:F3} mm，最大 ±{CorrectionRelaxedSizeTolerance:F2} mm）。最佳有效结果："
                    + $"胶宽 {best.glueWidth:F4}/{actualWidth:F4}（误差 {best.glueWidth - actualWidth:+0.0000;-0.0000;0.0000} mm），"
                    + $"胶高 {best.glueHeight:F4}/{actualHeight:F4}（误差 {best.glueHeight - actualHeight:+0.0000;-0.0000;0.0000} mm）。";
                if (lastRejection != null)
                    message += "\r\n" + lastRejection;
                throw new InvalidOperationException(message + "\r\n原参数未修改。");
            }
            finally
            {
                current?.Dispose();
            }
        }

        private static CorrectionFrameResult AcceptCorrectionCalibration(ImageSet candidate, ImageSet parameters,
            CorrectionFrameResult result, bool relaxed)
        {
            parameters.sizeCorrectionMatrix = parameters.GetSizeCorrectionMatrix().Clone();
            parameters.sizeCorrectionMatrix.WidthAngle = result.Measurement.glueWidthAngle;
            CommitCorrectionParameters(candidate, parameters);
            result.UsedRelaxedTolerance = relaxed;
            return result;
        }

        private static double GetCorrectionSizeError(Data measurement, double actualWidth, double actualHeight)
        {
            return Math.Max(Math.Abs(measurement.glueWidth - actualWidth), Math.Abs(measurement.glueHeight - actualHeight));
        }

        /// <summary>从当前原图提取完整物理轮廓、未矫正基准线及独立涂胶点索引，保留逐行对应关系供矫正试算复用。</summary>
        /// <param name="frameImage">当前有效原图，调用期间不得释放或修改。</param>
        /// <param name="frameSet">当前图片检测配置，须启用轮廓检测。</param>
        /// <param name="cameraKey">当前相机键，用于读取相机及激光平面标定。</param>
        /// <param name="imageKey">当前图片采集键，用于获取机器人位姿。</param>
        /// <param name="previousKey">上一图片采集键，允许为空；无上一图片时查找较早的位姿。</param>
        /// <param name="handEyeType">相机手眼类型，决定运动夹角计算方式。</param>
        /// <param name="motionAngle">输出运动与相机夹角，单位为度；关闭角度优化时为 NaN。</param>
        /// <param name="baseLine">输出尺寸矫正前的物理基准线，未启用或旧轮廓坐标模式时可为空。</param>
        /// <param name="glueRoi">输出同一原图的蓝框点索引，关闭独立涂胶检测时为空。</param>
        /// <returns>未乘尺寸矫正矩阵的完整轮廓，调用方负责释放。</returns>
        /// <exception cref="InvalidOperationException">原图裁剪、标定、位姿或轮廓参数无效，或没有有效轮廓。</exception>
        /// <remarks>联合提取一次激光并分别筛选涂胶和基准点。释放提取和标定的临时 Mat，不释放输入原图；调用期间相关参数不得并发修改。</remarks>
        private Mat GetCorrectionContour(Mat frameImage, ImageSet frameSet, string cameraKey,
            long imageKey, long? previousKey, CameraHandEyeType handEyeType, out double motionAngle, out BaseLineResult baseLine, out ImageGlueRoiSelection glueRoi)
        {
            baseLine = null;
            glueRoi = null;
            if (!frameSet.轮廓检测)
                throw new InvalidOperationException("未启用轮廓检测。");
            if (cutSet.scaleSize <= 0 || cutSet.ShowWidth <= 0 || cutSet.ShowHeight <= 0)
                throw new InvalidOperationException("显示尺寸或放大倍数无效。");
            if (!IsFiniteCorrectionValue(frameSet.minThreshold) || frameSet.minThreshold < 0 || frameSet.laserMinWidth <= 0)
                throw new InvalidOperationException("轮廓提取参数无效。");

            PoseParameters framePose = GetCorrectionRobotPose(imageKey, out PoseParameters earlierSample);
            motionAngle = double.NaN;
            if (frameSet.isUseAngleOpt)
            {
                // 首张图片没有前一张图像时，用采集记录中较早的位姿计算运动方向。
                PoseParameters previousPose = previousKey.HasValue
                    ? GetCorrectionRobotPose(previousKey.Value, out _) : earlierSample;
                motionAngle = GetCorrectionMotionAngle(cameraKey, handEyeType, framePose, previousPose);
            }

            var camera = GetCorrectionCameraParameter(Params.Param, cameraKey, "相机参数");
            var cameraCalibration = GetCorrectionCameraParameter(Params.CamPar, cameraKey, "相机内参");
            var lightPose = GetCorrectionCameraParameter(Params.LightInCam, cameraKey, "激光平面参数");
            int width = frameImage.Cols, height = frameImage.Rows;
            if (frameSet.启用裁剪)
            {
                if (!IsFiniteCorrectionValue(frameSet.LeftX) || !IsFiniteCorrectionValue(frameSet.RightX)
                    || !IsFiniteCorrectionValue(frameSet.TopY) || !IsFiniteCorrectionValue(frameSet.DownY)
                    || frameSet.LeftX < 0 || frameSet.TopY < 0 || frameSet.RightX > 1 || frameSet.DownY > 1
                    || frameSet.LeftX >= frameSet.RightX || frameSet.TopY >= frameSet.DownY)
                    throw new InvalidOperationException("裁剪范围无效。");
                width = (int)(frameImage.Cols * (frameSet.RightX - frameSet.LeftX));
                height = (int)(frameImage.Rows * (frameSet.DownY - frameSet.TopY));
            }
            if (width <= 0 || height <= 0)
                throw new InvalidOperationException("裁剪图像为空。");

            Mat pixels = null, expandedPixels = null, lightPoints = null, contour = null;
            try
            {
                pixels = Vision.ExtractDetectionPixels(frameImage, camera, frameSet, frameSet.isUseBaseLine, out expandedPixels);
                if (pixels.Empty())
                    throw new InvalidOperationException("没有提取到激光轮廓。");

                // 单帧尺寸检测使用激光坐标，无需额外生成机器人坐标点云。
                Vision.GetXY(cameraCalibration, lightPose, pixels, out lightPoints);
                Vision.scalePoint(lightPoints, cutSet, 90 - lightPose.rx, out contour);
                double angleScale = frameSet.isUseAngleOpt ? Math.Cos(motionAngle / 180 * Math.PI) : 1;
                if (!IsPositiveCorrectionValue(angleScale) || angleScale < 1e-6)
                    throw new InvalidOperationException("运动方向与相机夹角无法用于尺寸矫正。");
                for (int index = 0; index < contour.Rows; index++)
                    contour.At<double>(index, 0) *= angleScale;
                baseLine = Vision.PrepareDetectionBaseLine(frameImage, camera, cameraCalibration, lightPose,
                    frameSet, cutSet, pixels, expandedPixels, angleScale, false);
                glueRoi = ImageGlueRoiSelection.Create(pixels, camera, frameSet, frameImage.Cols, frameImage.Rows);
                return contour;
            }
            catch
            {
                contour?.Dispose();
                throw;
            }
            finally
            {
                pixels?.Dispose();
                expandedPixels?.Dispose();
                lightPoints?.Dispose();
            }
        }

        /// <summary>按图像时间戳取独立位姿；禁止沿用上一张或超出记录范围的位姿。</summary>
        private PoseParameters GetCorrectionRobotPose(long imageKey, out PoseParameters earlierSample)
        {
            earlierSample = null;
            if (robotPoseKeys.Count != robotPoseValues.Count)
                throw new InvalidOperationException("机器人位姿时间戳与数据数量不一致。");
            PoseParameters pose = null;
            for (int index = 0; index < robotPoseKeys.Count; index++)
            {
                if (imageKey == robotPoseKeys[index])
                {
                    pose = robotPoseValues[index];
                    earlierSample = index > 0 ? robotPoseValues[index - 1] : null;
                    break;
                }
                if (index > 0 && robotPoseKeys[index - 1] < imageKey && imageKey < robotPoseKeys[index])
                {
                    earlierSample = robotPoseValues[index - 1];
                    HMatrixTransform.mathHPose(earlierSample, robotPoseValues[index], out pose,
                        (imageKey - robotPoseKeys[index - 1]) / (double)(robotPoseKeys[index] - robotPoseKeys[index - 1]));
                    break;
                }
            }
            if (pose == null || !IsFiniteCorrectionValue(pose.x) || !IsFiniteCorrectionValue(pose.y)
                || !IsFiniteCorrectionValue(pose.z) || !IsFiniteCorrectionValue(pose.rx)
                || !IsFiniteCorrectionValue(pose.ry) || !IsFiniteCorrectionValue(pose.rz)
                || !IsFiniteCorrectionValue(pose.R7))
                throw new InvalidOperationException("图像时间戳没有对应的有效机器人位姿。");
            return pose;
        }

        /// <summary>
        /// 为尺寸矫正读取对应相机的中心标定和手眼变换，使用前后帧位姿计算中心 XY 平面的运动投影夹角。
        /// </summary>
        /// <param name="cameraKey">当前标定组中相机的键。</param>
        /// <param name="handEyeType">相机的手眼模式，用于选择相机到法兰、固定基座标定或七轴预测。</param>
        /// <param name="framePose">当前图像的机器人位姿。七轴模式下使用其中的 R7 预测当前相机位姿。</param>
        /// <param name="previousPose">早于当前图像的机器人位姿，用于求取传感器中心相对位移。</param>
        /// <returns>用于尺寸矫正的 0 到 90 度夹角。</returns>
        /// <exception cref="InvalidOperationException">缺少前一位姿或标定，七轴预测失败，或投影夹角无效。</exception>
        /// <remarks>方法会释放临时变换矩阵。共享标定在调用期间须保持有效且不可变。</remarks>
        private double GetCorrectionMotionAngle(string cameraKey, CameraHandEyeType handEyeType,
            PoseParameters framePose, PoseParameters previousPose)
        {
            if (previousPose == null)
                throw new InvalidOperationException("启用角度优化，但没有较早的机器人位姿。");
            Mat camToTool = null, predictedCam1ToBase = null;
            try
            {
                var camToCam1 = GetCorrectionCameraParameter(Params.CamToCam1, cameraKey, "CamToCam1");
                var centerToCam1 = GetCorrectionCameraParameter(Params.CenterToCam1, cameraKey, "CenterToCam1");
                Mat cam1ToBase = null;
                if (handEyeType == CameraHandEyeType.EyeInHand)
                {
                    camToTool = GetCorrectionCameraParameter(Params.Cam1ToTool, cameraKey, "Cam1ToTool") * camToCam1;
                }
                else
                {
                    if (handEyeType == CameraHandEyeType.SevenAxis)
                    {
                        var calibration = GetCorrectionCameraParameter(Params.SevenAxisCalibration, cameraKey, "七轴标定参数");
                        if (!SevenAxisRobotSupport.TryPredictCam1ToBase(calibration, framePose.R7,
                            out predictedCam1ToBase, out string error))
                            throw new InvalidOperationException("七轴相机位姿计算失败：" + error);
                        cam1ToBase = predictedCam1ToBase;
                    }
                    else
                    {
                        cam1ToBase = GetCorrectionCameraParameter(Params.Cam1ToBase, cameraKey, "Cam1ToBase");
                    }
                }
                double angle = Vision.GetRobotAndCamAngle(SevenAxisRobotSupport.GetLegacyAngleType(handEyeType),
                    camToCam1, centerToCam1, cam1ToBase, camToTool, framePose, previousPose);
                if (!IsFiniteCorrectionValue(angle))
                    throw new InvalidOperationException("相机 Z 轴或传感器中心移动方向在中心 XY 平面上的投影无效。");
                return angle;
            }
            finally
            {
                camToTool?.Dispose();
                predictedCam1ToBase?.Dispose();
            }
        }

        private T GetCorrectionCameraParameter<T>(Dictionary<string, Dictionary<string, T>> groups,
            string cameraKey, string parameterName) where T : class
        {
            if (groups == null || string.IsNullOrWhiteSpace(CamParamName)
                || !groups.TryGetValue(CamParamName, out var cameras) || cameras == null
                || !cameras.TryGetValue(cameraKey, out T value) || value == null)
                throw new InvalidOperationException("缺少" + parameterName + "。");
            return value;
        }

        /// <summary>沿用原有无原图点索引的轮廓复检入口，供已有轮廓调用使用。</summary>
        /// <param name="originalContour">未乘尺寸矫正矩阵的完整轮廓，不修改或释放。</param>
        /// <param name="frameSet">本次检测图片参数。</param>
        /// <param name="baseLine">可为空的尺寸矫正前物理基准线。</param>
        /// <returns>本次复检结果，调用方负责释放；启用蓝框但无索引时明确检测失败。</returns>
        private CorrectionFrameResult DetectCorrectionContour(Mat originalContour, ImageSet frameSet, BaseLineResult baseLine = null)
        {
            return DetectCorrectionContourWithRoi(originalContour, frameSet, baseLine, null);
        }

        /// <summary>对完整轮廓应用候选尺寸矩阵并执行一次 ROI 检测；校准要求有效尺寸，允许公差或气泡结果为 NG。</summary>
        /// <param name="originalContour">未乘尺寸矫正矩阵的完整轮廓，不修改或释放。</param>
        /// <param name="frameSet">本次试算图片配置，不修改其矩阵或 ROI。</param>
        /// <param name="baseLine">未矫正的物理基准线，旧轮廓坐标模式可为空。</param>
        /// <param name="glueRoi">与原始轮廓逐行对应的蓝框点索引，关闭独立检测时可为空。</param>
        /// <returns>包含完整显示轮廓及本次测量的结果，调用方负责释放。</returns>
        /// <exception cref="InvalidOperationException">完整轮廓、基准线或蓝框无效，或没有检出有效尺寸。</exception>
        /// <remarks>在参数锁定期间调用；临时结果在异常时释放，输入点集不受影响。</remarks>
        private CorrectionFrameResult DetectCorrectionContourWithRoi(Mat originalContour, ImageSet frameSet, BaseLineResult baseLine, ImageGlueRoiSelection glueRoi)
        {
            var result = new CorrectionFrameResult();
            try
            {
                result.CorrectedContour = originalContour.Clone();
                Vision.ApplySizeCorrection(result.CorrectedContour, frameSet);
                if (frameSet.离散去噪)
                {
                    if (!IsPositiveCorrectionValue(frameSet.分段距离) || frameSet.成段点数 <= 0)
                        throw new InvalidOperationException("离散去噪参数无效。");
                    Vision.TrajectoryDiscreteFilter(result.CorrectedContour, out result.DetectionContour,
                        frameSet.分段距离 * cutSet.scaleSize, frameSet.成段点数);
                }
                else
                {
                    result.DetectionContour = result.CorrectedContour.Clone();
                }
                if (result.DetectionContour.Empty())
                    throw new InvalidOperationException("滤波后的轮廓为空。");
                if (frameSet.isUseBaseLine && !frameSet.baseLineInImageCoordinates)
                    ValidateCorrectionBaseLine(result.DetectionContour, frameSet);

                bool existGlue = false;
                var detectionTrace = new List<string>();
                Vision.singleFrameDetAndResult(result.DetectionContour, frameSet, cutSet, ref existGlue,
                    ref result.Measurement, ref result.Inspection, ref result.MaxRegion, ref result.Rectangle,
                    result.CorrectedContour, detectionTrace.Add,
                    Vision.TransformBaseLine(baseLine, frameSet.GetSizeCorrectionMatrix()), glueRoi);
                if (!existGlue || !IsPositiveCorrectionValue(result.Measurement.glueWidth)
                    || !IsPositiveCorrectionValue(result.Measurement.glueHeight)
                    || !IsPositiveCorrectionValue(result.Measurement.glueArea))
                    throw new InvalidOperationException("没有检测到有效胶宽、胶高。" + string.Join("；", detectionTrace));
                if (frameSet.isUseBaseLine && (!IsFiniteCorrectionValue(result.Measurement.item0)
                    || !IsFiniteCorrectionValue(result.Measurement.item1)
                    || !IsFiniteCorrectionValue(result.Measurement.item2)
                    || !IsFiniteCorrectionValue(result.Measurement.item3)
                    || Math.Abs(result.Measurement.item0) + Math.Abs(result.Measurement.item1) < 1e-9))
                    throw new InvalidOperationException("基准线拟合结果无效。");
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        private static void ValidateCorrectionBaseLine(Mat points, ImageSet frameSet)
        {
            using (Mat selected = new Mat())
            {
                int pointCount = 0;
                double firstX = 0, firstY = 0;
                bool distinctPoints = false;
                foreach (RectData region in new[] { frameSet.baseLineRegion1, frameSet.baseLineRegion2 })
                {
                    if (region == null || !IsPositiveCorrectionValue(region.Width) || !IsPositiveCorrectionValue(region.Height)
                        || !IsFiniteCorrectionValue(region.CenterX) || !IsFiniteCorrectionValue(region.CenterY)
                        || !IsFiniteCorrectionValue(region.Angle))
                        throw new InvalidOperationException("基准线检测框无效。");
                    Vision.GetPointsInRotatedRect(points.CvPtr, selected.CvPtr,
                        region.CenterX, region.CenterY, region.Width, region.Height, region.Angle);
                    for (int index = 0; index < selected.Rows; index++)
                    {
                        double x = selected.At<double>(index, 0), y = selected.At<double>(index, 1);
                        if (pointCount == 0)
                        {
                            firstX = x;
                            firstY = y;
                        }
                        else if (Math.Abs(x - firstX) + Math.Abs(y - firstY) > 1e-9)
                        {
                            distinctPoints = true;
                        }
                        pointCount++;
                    }
                }
                if (pointCount < 2 || !distinctPoints)
                    throw new InvalidOperationException("基准线检测框内没有足够的有效点。");
            }
        }

        private static bool IsFiniteCorrectionValue(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static bool IsPositiveCorrectionValue(double value)
        {
            return IsFiniteCorrectionValue(value) && value > 0;
        }

        private static RectData CloneCorrectionRegion(RectData region)
        {
            if (region == null)
                return null;
            return new RectData
            {
                Id = region.Id,
                X = region.X,
                Y = region.Y,
                Width = region.Width,
                Height = region.Height,
                Angle = region.Angle,
                IsDraggable = region.IsDraggable,
                IsRotatable = region.IsRotatable,
                StrokeColor = region.StrokeColor,
                StrokeThickness = region.StrokeThickness
            };
        }

        private static RectData TransformCorrectionRegion(RectData region, SizeCorrectionMatrix matrix)
        {
            if (region == null)
                return null;
            matrix.TransformRectangle(region.CenterX, region.CenterY, region.Width, region.Height, region.Angle,
                out double centerX, out double centerY, out double width, out double height, out double angle);
            RectData transformed = CloneCorrectionRegion(region);
            transformed.Width = width;
            transformed.Height = height;
            transformed.X = centerX - width / 2;
            transformed.Y = centerY - height / 2;
            transformed.Angle = angle;
            return transformed;
        }

        /// <summary>从参考参数到新矩阵，变换两个框的四角并用外接旋转矩形近似。</summary>
        private static void ApplyCorrectionMatrix(ImageSet frameSet, SizeCorrectionMatrix matrix, ImageSet reference = null)
        {
            matrix.Validate();
            reference = reference ?? frameSet;
            SizeCorrectionMatrix delta = reference.GetSizeCorrectionMatrix().Inverse().Then(matrix);
            RectData region1 = reference.isUseBaseLine && !reference.baseLineInImageCoordinates
                ? TransformCorrectionRegion(reference.baseLineRegion1, delta) : CloneCorrectionRegion(reference.baseLineRegion1);
            RectData region2 = reference.isUseBaseLine && !reference.baseLineInImageCoordinates
                ? TransformCorrectionRegion(reference.baseLineRegion2, delta) : CloneCorrectionRegion(reference.baseLineRegion2);
            frameSet.sizeCorrectionMatrix = matrix.Clone();
            frameSet.correctionScaleSizeX = 1;
            frameSet.correctionScaleSizeY = 1;
            frameSet.baseLineRegion1 = region1;
            frameSet.baseLineRegion2 = region2;
        }

        private static void CommitCorrectionParameters(ImageSet target, ImageSet candidate)
        {
            target.sizeCorrectionMatrix = candidate.GetSizeCorrectionMatrix().Clone();
            target.correctionScaleSizeX = 1;
            target.correctionScaleSizeY = 1;
            target.baseLineRegion1 = CloneCorrectionRegion(candidate.baseLineRegion1);
            target.baseLineRegion2 = CloneCorrectionRegion(candidate.baseLineRegion2);
        }

        /// <summary>读取当前帧的尺寸矫正矩阵，将胶宽、胶高矫正比例以三位小数显示。</summary>
        /// <param name="frameSet">提供完整精度的尺寸矫正参数。</param>
        /// <remarks>在 UI 线程更新只读控件。矫正矩阵无效时用短横线提示。</remarks>
        private void ShowCorrectionRatios(ImageSet frameSet)
        {
            try
            {
                SizeCorrectionMatrix matrix = frameSet.GetSizeCorrectionMatrix();
                correctionScaleSizeXNumericUpDown.Text = matrix.WidthRatio.ToString("F3");
                correctionScaleSizeYNumericUpDown.Text = matrix.HeightRatio.ToString("F3");
            }
            catch (InvalidOperationException)
            {
                correctionScaleSizeXNumericUpDown.Text = "-";
                correctionScaleSizeYNumericUpDown.Text = "-";
            }
        }

        /// <summary>展示指定相机的矫正复检结果，以三位小数显示该帧的尺寸补偿系数和机器人夹角。</summary>
        /// <param name="outcome">已成功计算的矫正结果，包含轮廓、测量和判定，调用期间须有效。</param>
        /// <param name="frameSet">已提交的单帧检测参数，用于显示矫正系数和基准框。</param>
        /// <remarks>在 UI 线程调用。显示控件持有轮廓和胶区 Mat 的独立副本，调用方仍负责释放 outcome。</remarks>
        private void ShowCorrectionFrameResult(CorrectionFrameResult outcome, ImageSet frameSet)
        {
            imageSet = frameSet;
            // 界面保存自己的 Mat 副本，不能引用即将被批量流程释放的临时结果。
            hXLDCont10mm?.Dispose();
            hXLDCont10mm3D?.Dispose();
            outMaxRegion?.Dispose();
            outRegionRectangle2?.Dispose();
            hXLDCont10mm = outcome.CorrectedContour.Clone();
            hXLDCont10mm3D = outcome.DetectionContour.Clone();
            outMaxRegion = outcome.MaxRegion.Clone();
            outRegionRectangle2 = outcome.Rectangle.Clone();
            resultData = outcome.Measurement;
            bResult = outcome.Inspection;
            robotAndCamAngle = outcome.MotionAngle;
            ShowCorrectionRatios(imageSet);
            robotAndCamAngleNumericUpDown.Text = outcome.MotionAngle.ToString("F3");

            hWindowModel.RemoveRect("baseLineRegion1");
            hWindowModel.RemoveRect("baseLineRegion2");
            ShowPreparedGlueResult();
            RefreshCorrectionBaseLineRegions();
        }

        /// <summary>基准框始终在原图编辑，检测结果界面只显示拟合后的物理基准线。</summary>
        private void RefreshCorrectionBaseLineRegions()
        {
            hWindowModel.RemoveRect("baseLineRegion1");
            hWindowModel.RemoveRect("baseLineRegion2");
            if (showBaseLineDetRegion.IsChecked == true && showImageComboBox.SelectedIndex == 0
                && imageSet != null && hImage != null && !hImage.Empty())
            {
                try { EnsureImageBaseLineRegions(); }
                catch (Exception ex)
                {
                    showBaseLineDetRegion.IsChecked = false;
                    System.Windows.Forms.MessageBox.Show(ex.Message + "\r\n可右键“显示原图基准线框”，重新设置当前图片的基准框。");
                    return;
                }
                imageSet.baseLineRegion1 = hWindowModel.AddRotatedRect("baseLineRegion1",
                    imageSet.baseLineRegion1.CenterX, imageSet.baseLineRegion1.CenterY,
                    imageSet.baseLineRegion1.Width, imageSet.baseLineRegion1.Height, imageSet.baseLineRegion1.Angle, true, Colors.Green);
                imageSet.baseLineRegion2 = hWindowModel.AddRotatedRect("baseLineRegion2",
                    imageSet.baseLineRegion2.CenterX, imageSet.baseLineRegion2.CenterY,
                    imageSet.baseLineRegion2.Width, imageSet.baseLineRegion2.Height, imageSet.baseLineRegion2.Angle, true, Colors.Green);
            }
        }

        /// <summary>初始化图像基准线区域，或按当前标定和宽度补偿将旧基准线区域转换到原图坐标。</summary>
        /// <param name="reset">为 true 时按当前裁剪范围重建区域，为 false 时复用已有的原图区域。</param>
        /// <remarks>在 UI 线程使用当前图像和相机参数，转换结果写入当前图像参数。</remarks>
        private void EnsureImageBaseLineRegions(bool reset = false)
        {
            if (imageSet.baseLineInImageCoordinates && !reset) return;
            RectData[] regions;
            if (reset || (string.IsNullOrEmpty(imageSet.baseLineRegion1?.Id) && string.IsNullOrEmpty(imageSet.baseLineRegion2?.Id)))
            {
                double left = imageSet.启用裁剪 ? imageSet.LeftX * hImage.Cols : 0;
                double right = imageSet.启用裁剪 ? imageSet.RightX * hImage.Cols : hImage.Cols;
                double centerY = (imageSet.启用裁剪 ? (imageSet.TopY + imageSet.DownY) / 2 : 0.5) * hImage.Rows;
                double width = Math.Max(8, (right - left) * 0.08), height = Math.Max(20, hImage.Rows * 0.25);
                regions = new[]
                {
                    new RectData { Id = "baseLineRegion1", X = left + (right - left) * 0.15, Y = centerY - height / 2, Width = width, Height = height },
                    new RectData { Id = "baseLineRegion2", X = left + (right - left) * 0.30, Y = centerY - height / 2, Width = width, Height = height }
                };
            }
            else
            {
                var camera = GetCorrectionCameraParameter(Params.Param, camKey, "相机参数");
                var calibration = GetCorrectionCameraParameter(Params.CamPar, camKey, "相机内参");
                var lightPose = GetCorrectionCameraParameter(Params.LightInCam, camKey, "激光平面参数");
                regions = Vision.ConvertLegacyBaseLineRegions(hImage, camera, calibration, lightPose, imageSet, cutSet,
                    imageSet.isUseAngleOpt ? Vision.GetRobotAndCamAngleScale(robotAndCamAngle) : 1);
            }
            imageSet.baseLineRegion1 = regions[0];
            imageSet.baseLineRegion2 = regions[1];
            imageSet.baseLineImageWidth = hImage.Cols;
            imageSet.baseLineImageHeight = hImage.Rows;
            imageSet.baseLineInImageCoordinates = true;
            isAlter = true;
        }

        /// <summary>读取当前界面的实测宽度，在界面线程按检测侧别解析。</summary>
        /// <param name="frameSet">提供检测宽度侧别的逐帧参数。</param>
        /// <returns>有效的实测胶宽，单位为毫米。</returns>
        private double GetActualCorrectionWidth(ImageSet frameSet)
        {
            return ParseActualCorrectionWidth(frameSet, ReadActualCorrectionWidths());
        }

        /// <summary>读取实测宽度文本快照，供同步检测或后台逐帧矫正使用。</summary>
        /// <returns>按整胶、左侧、右侧排列的原始文本，单位为毫米。</returns>
        /// <remarks>只在 UI 线程调用；文本在实际检测侧别确定后再解析。</remarks>
        private (string Whole, string Left, string Right) ReadActualCorrectionWidths()
        {
            return (actualGlueWidthNumericUpDown.Text, actualLeftGlueWidthNumericUpDown.Text, actualRightGlueWidthNumericUpDown.Text);
        }

        /// <summary>根据实际检测用的宽度侧别解析用户输入的实测胶宽。</summary>
        /// <param name="frameSet">主相机实际参与判定的图片参数，含完整或半侧胶宽配置。</param>
        /// <param name="widths">整胶、左侧、右侧三种实测宽度文本，使用当前区域格式。</param>
        /// <returns>目标实测宽度，单位为毫米。</returns>
        /// <exception cref="InvalidOperationException">所需侧别的输入缺失或不是有效正数。</exception>
        private static double ParseActualCorrectionWidth(ImageSet frameSet, (string Whole, string Left, string Right) widths)
        {
            int side = Vision.GetGlueWidthSide(frameSet);
            string text = side == 1 ? widths.Left : side == 2 ? widths.Right : widths.Whole;
            string label = side == 1 ? _3DLaserGlueInspection.Resources.LanguageDict.ActualLeftGlueWidth
                : side == 2 ? _3DLaserGlueInspection.Resources.LanguageDict.ActualRightGlueWidth : _3DLaserGlueInspection.Resources.LanguageDict.ActuallyGlueWidth;
            if (!double.TryParse(text, out double width) || !IsPositiveCorrectionValue(width))
                throw new InvalidOperationException(string.Format(_3DLaserGlueInspection.Resources.LanguageDict.ActualCorrectionValueInvalid, label));
            return width;
        }

        /// <summary>矫正当前固定参数位置。融合段使用在线投影截面试算并同步全部相机，其他段使用当前相机原轮廓。</summary>
        /// <param name="sender">单图矫正按钮，不读取其状态。</param>
        /// <param name="e">点击事件，不修改事件标记。</param>
        /// <remarks>UI 线程调用；没有实际图片时不执行，异常沿用既有事件边界提示。</remarks>
        private void correctionButton_Click(object sender, RoutedEventArgs e)
        {
            if (isCorrectingRange || cutSet == null || imageSet == null
                || (!cutSet.UseLaserSectionFusion && (hImage == null || hImage.Empty())))
                return;
            try
            {
                if (!double.TryParse(actualGlueHeightNumericUpDown.Text, out double actualHeight)
                    || !IsPositiveCorrectionValue(actualHeight))
                    throw new InvalidOperationException("请输入有效的实际胶高。");
                int cutIndex = cutSetListBox.SelectedIndex;
                if (cutSet.UseLaserSectionFusion)
                {
                    SaveOriginalImageRegions(true);
                    int parameter = selectPictureListBox.SelectedIndex;
                    var trial = CalibrateFusionFrame(cutSet, cutIndex, parameter, ReadActualCorrectionWidths(), actualHeight);
                    using (trial.Outcome)
                    {
                        if (trial.Outcome.Error != null) throw new InvalidOperationException(trial.Outcome.Error);
                        SetFusionCorrectionMatrix(cutSet, cutSet.isCoefficientSharing ? 0 : parameter,
                            cutSet.isCoefficientSharing ? cutSet.ImageNum - 1 : parameter, trial.Matrix);
                        isAlter = true;
                        ShowFusionInspectionResult();
                        System.Windows.Forms.MessageBox.Show(FormatCorrectionSuccess(trial.Outcome));
                    }
                    return;
                }
                double actualWidth = GetActualCorrectionWidth(imageSet);
                int cameraIndex = selectCamListBox.SelectedIndex;
                int pictureIndex = GetAlignedImageId(cutIndex, selectCamListBox.SelectedIndex, selectPictureListBox.SelectedIndex);
                if (cutIndex < 0 || cameraIndex < 0 || pictureIndex < 0 || string.IsNullOrEmpty(camKey)
                    || cutIndex >= ImageKeys.Count || !ImageKeys[cutIndex].TryGetValue(camKey, out var imageKeys)
                    || pictureIndex >= imageKeys.Count)
                    throw new InvalidOperationException("当前图片没有对应的采集记录。");
                if (!TryGetCurrentCameraHandEyeType(out CameraHandEyeType handEyeType)
                    || !ValidateCurrentCameraRobotPoseFormat(handEyeType))
                    return;

                ImageSet candidate = imageSet.Clone();
                string completionMessage;
                long? previousKey = pictureIndex > 0 ? (long?)imageKeys[pictureIndex - 1] : null;
                using (CorrectionFrameResult outcome = CorrectCalibrationFrame(hImage, candidate, camKey,
                    imageKeys[pictureIndex], previousKey, handEyeType, actualWidth, actualHeight))
                {
                    if (outcome.Error != null)
                        throw new InvalidOperationException(outcome.Error);
                    var changes = new List<KeyValuePair<ImageSet, ImageSet>>
                    {
                        new KeyValuePair<ImageSet, ImageSet>(imageSet, candidate)
                    };
                    if (cutSet.isCoefficientSharing)
                    {
                        // 共享同一个绝对矩阵；各帧的框从各自原矩阵变换，且不共用对象引用。
                        foreach (ImageSet frame in cutSet.imageSet[cameraIndex])
                        {
                            if (ReferenceEquals(frame, imageSet))
                                continue;
                            ImageSet shared = frame.Clone();
                            ApplyCorrectionMatrix(shared, candidate.GetSizeCorrectionMatrix());
                            changes.Add(new KeyValuePair<ImageSet, ImageSet>(frame, shared));
                        }
                    }
                    foreach (var change in changes)
                        CommitCorrectionParameters(change.Key, change.Value);
                    isAlter = true;
                    ShowCorrectionFrameResult(outcome, imageSet);
                    completionMessage = FormatCorrectionSuccess(outcome);
                }
                System.Windows.Forms.MessageBox.Show(completionMessage);
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(ex.Message);
            }
        }

        /// <summary>生成矫正成功后的提示，保留放宽误差时的实测复检结果。</summary>
        /// <param name="outcome">已通过矫正复检的结果。</param>
        /// <returns>可直接用于设置界面消息框的提示。</returns>
        private static string FormatCorrectionSuccess(CorrectionFrameResult outcome)
        {
            string message = _3DLaserGlueInspection.Resources.LanguageDict.CorrectionSuccessful;
            if (outcome.UsedRelaxedTolerance)
                message += $"\r\n按放宽精度 ±{CorrectionRelaxedSizeTolerance:F2} mm 通过。"
                    + $"复检胶宽 {outcome.Measurement.glueWidth:F4} mm，胶高 {outcome.Measurement.glueHeight:F4} mm。";
            return message;
        }

        private void coefficientSharingCheck_Checked(object sender, RoutedEventArgs e)
        {

        }

        private void runTest_Click(object sender, RoutedEventArgs e)
        {

            ////测试
            //// 数据
            //List<double[]> pose3D = new List<double[]>
            //{
            //    new double[] { 10, 20, 30 },
            //    new double[] { 15, 25, 35 },
            //    new double[] { 22, 18, 40 },
            //    new double[] { 30, 12, 50 },
            //};

            //double[] controlRows = new double[] { 100, 400 };   // 首尾 2D y
            //double[] controlCols = new double[] { 50, 500 };   // 首尾 2D x

            //// 标定
            //var mapper = new ProjectionMapper();
            //mapper.Calibrate(pose3D, controlRows, controlCols);

            //// 映射
            //double[] result = mapper.To2D(new double[] { 20, 20, 38 });
            //Console.WriteLine($"2D: ({result[0]:F1}, {result[1]:F1})");

            //// ========== 矩阵读取 ========== 写到前面相机、车型或段位切换
            //mapper.LoadFromFile("");

        }

        /// <summary>按固定参数 ID 的显示范围读取实际位姿，执行二维轨迹映射标定并打开点选预览。</summary>
        /// <param name="sender">轨迹映射按钮，不读取其状态。</param>
        /// <param name="e">点击事件，不修改事件标记。</param>
        /// <remarks>仅在 UI 线程调用；缺图时拒绝不完整标定，成功后沿用既有参数未保存状态。</remarks>
        private void runMappingTrajectory_Click(object sender, RoutedEventArgs e)
        {
            if (cutSetListBox.SelectedIndex >= 0 && selectCamListBox.SelectedIndex >= 0 )
            {
                try
                {

                    //读取相机的机器人坐标
                    camKey = $"Cam{selectCamListBox.SelectedIndex + 1}";
                    pose3D = new List<double[]>();

                    if (Robot3DPoseDict.ContainsKey(camKey) && Robot3DPoseDict[camKey][cutSetListBox.SelectedIndex].Count > 0 )
                    {
                        bool CamEnabled = camKey == "Cam1" ? set.CutSets[cutSetListBox.SelectedIndex].CamEnabled[0] :
                                   camKey == "Cam2" ? set.CutSets[cutSetListBox.SelectedIndex].CamEnabled[1] :
                                   camKey == "Cam3" ? set.CutSets[cutSetListBox.SelectedIndex].CamEnabled[2] :
                                   set.CutSets[cutSetListBox.SelectedIndex].CamEnabled[3];

                        //判断相机是否启用
                        if (!CamEnabled)
                        {
                            //请先选择车型、路线和相机，并执行3D点云提取。
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.CameraDisabledCannotMap);
                            return;
                        }

                        if (set.XLDDatas[cutSetListBox.SelectedIndex].ControlRows.Length <= 1 || 
                            set.CutSets[cutSetListBox.SelectedIndex].StartImageIndex<0  || 
                            set.CutSets[cutSetListBox.SelectedIndex].EndImageIndex<= set.CutSets[cutSetListBox.SelectedIndex].StartImageIndex)
                        {
                            //请先选择车型、路线和相机，并执行3D点云提取。
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.Set2DDetectionTrajectoryAndStartEndFirst);
                            return;
                        }

                        //判断长度是否足够
                        if (set.CutSets[cutSetListBox.SelectedIndex].EndImageIndex >= set.CutSets[cutSetListBox.SelectedIndex].ImageNum)
                        {
                            //请先选择车型、路线和相机，并执行3D点云提取。
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.EndPointNumberTooLarge);
                            return;
                        }



                        if (!TryLoadAlignedPoseRange(cutSetListBox.SelectedIndex, camKey)) return;

                        // 显示3d

                        //读取2D坐标
                        if (carTypeComboBox.SelectedIndex >= 0)
                        {
                            if (cutSetListBox.SelectedIndex >= 0)
                            {
                                controlRows = set.XLDDatas[cutSetListBox.SelectedIndex].ControlRows;
                                controlCols = set.XLDDatas[cutSetListBox.SelectedIndex].ControlCols;
                            }
                            else
                            {
                                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheNumberOfSegmentsFirst);
                            }
                        }
                        else
                        {
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.PleaseSelectTheVehicleModelFirst);
                        }

                        isAlter = true;

                        //// ========== 标定 ==========
                        //var mapper = new ProjectionMapper();
                        set.mapper.Calibrate(pose3D, controlRows, controlCols);

                        // ========== 单点投影 ========== 
                        double[] p3d = pose3D[0];
                        double[] p2d = set.mapper.To2D(p3d);
                        Console.WriteLine($"2D: ({p2d[0]:F2}, {p2d[1]:F2})");

                        // ========== 批量投影 ==========
                        List<double[]> results = set.mapper.To2D(pose3D);
                        for (int i = 0; i < results.Count; i++)
                            Console.WriteLine($"({pose3D[i][0]:F2}, {pose3D[i][1]:F2},{pose3D[i][2]:F2}, {results[i][0]:F2},{results[i][1]:F2})");

                        if (results.Count == 0)
                            System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoTrajectorySet);
                        else
                            OpenTrajectoryLocationView();

                    }
                    else
                    {
                        //请先选择车型、路线和相机，并执行3D点云提取。
                        System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.SelectVehicleRouteCameraAndExtract3D);
                        return;
                    }

                      
                }
                catch (Exception ex)
                {
                    //请先选择车型、路线和相机，并执行3D点云提取。
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.ErrorWithMessage + ex.Message + "!");
                    return;
                }
            }
            else
            {
                //请先选择车型、路线和相机，并执行3D点云提取。
                System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.SelectVehicleRouteCameraAndExtract3D);
                return;

            }

        }

        /// <summary>按胶长检测的参数 ID 范围遍历对应实际图片，累计胶长及参数起止 ID。</summary>
        /// <param name="sender">胶长检测按钮，不读取其状态。</param>
        /// <param name="e">点击事件，不修改事件标记。</param>
        /// <remarks>在 UI 线程串行试检，切换结果页前进入自动试检状态。缺少对应图片的位置不参与计算，结束后恢复交互状态。</remarks>
        private void glueLenthDetButton_Click(object sender, RoutedEventArgs e)
        {
            //初始化
            glueLenthResultStartID = -1;
            glueLenthResultEndID = -1;
            glueLenthResultStartPose = new PoseParameters();
            glueLenthResultEndPose = new PoseParameters();
            glueLenth = -1;

            isAuto = true;
            try
            {
                showImageComboBox.SelectedIndex = GlueDetectionResultView;
                for (int i = 0; i < cutSet.ImageNum; i++)
                {
                    if (i >= cutSet.glueStartID && cutSet.glueEndID > i
                        && GetAlignedImageId(cutSetListBox.SelectedIndex, selectCamListBox.SelectedIndex, i) >= 0)
                    {
                        selectPictureListBox.SelectedIndex = i;
                    }
                }
            }
            finally { isAuto = false; }

            // 结果逻辑处理
            if (glueLenthResultStartID >= 0 && glueLenthResultEndID > glueLenthResultStartID)
            {
                double dx = glueLenthResultEndPose.x - glueLenthResultStartPose.x;
                double dy = glueLenthResultEndPose.y - glueLenthResultStartPose.y;
                double dz = glueLenthResultEndPose.z - glueLenthResultStartPose.z;

                glueLenth = Math.Sqrt(Math.Pow(dx * 1000, 2) + Math.Pow(dy * 1000, 2) + Math.Pow(dz * 1000, 2));
            }

            //结果显示
            glueLenthLabel.Content = $"{glueLenth:F3} mm";

            OverlapStartIDLabel.Content = $"{glueLenthResultStartID}";
            OverlapEndIDLabel.Content = $"{glueLenthResultEndID}";


        }


        private void updateBaseLineRegion()
        {
            // 视图的 SelectionChanged 触发时索引已更新，框仍属于离开前的原图。
            if (imageSet == null || !imageSet.baseLineInImageCoordinates) return;
            if (hWindowModel.RectExists("baseLineRegion1"))
            {
                imageSet.baseLineRegion1 = hWindowModel.GetRectData("baseLineRegion1");
            }
            if (hWindowModel.RectExists("baseLineRegion2"))
            {
                imageSet.baseLineRegion2 = hWindowModel.GetRectData("baseLineRegion2");
            }

        }

        private void BaseLineMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || showImageComboBox.SelectedIndex != 0
                || imageSet == null || !imageSet.baseLineInImageCoordinates || showBaseLineDetRegion.IsChecked != true) return;
            baseLineDragFrame = imageSet;
            baseLineDragRegions = new[] { Vision.CloneBaseLineRegion(imageSet.baseLineRegion1), Vision.CloneBaseLineRegion(imageSet.baseLineRegion2) };
        }

        private void BaseLineMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (showImageComboBox.SelectedIndex == 0) SaveOriginalImageRegions(true);
            baseLineDragFrame = null;
            baseLineDragRegions = null;
        }


        private void showBaseLineDetRegion_Checked(object sender, RoutedEventArgs e)
        {
            if (showBaseLineDetRegion.IsChecked == true)
            {
                //判断是否有图片
                if (hImage == null)
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoImage);
                    return;
                }
                if (cutSet == null || imageSet == null)
                {
                    System.Windows.Forms.MessageBox.Show(_3DLaserGlueInspection.Resources.LanguageDict.NoDetectionParameters);
                    return;
                }

                // 原图调框无需先执行轮廓检测。
                if (showImageComboBox.SelectedIndex != 0)
                {
                    showImageComboBox.SelectedIndex = 0;
                }

                RefreshCorrectionBaseLineRegions();
            }
            else
            {
                updateBaseLineRegion();

                hWindowModel.RemoveRect("baseLineRegion1");
                hWindowModel.RemoveRect("baseLineRegion2");
            }
            
        }

        /// <summary>所有候选参数计算成功后才提交，范围外图片和失败前的原参数均不受影响。</summary>
        private static int InitializeCorrectionFrames(IList<ImageSet> frames, int startId, int endId)
        {
            if (frames == null || startId < 0 || endId < startId || endId >= frames.Count)
                throw new InvalidOperationException("初始化图像范围没有对应的图像参数。");
            var changes = new List<KeyValuePair<ImageSet, ImageSet>>();
            for (int index = startId; index <= endId; index++)
            {
                ImageSet frame = frames[index];
                if (frame == null)
                    throw new InvalidOperationException($"图像 ID {index} 没有对应的图像参数，未执行初始化。");
                ImageSet candidate = frame.Clone();
                bool oldMatrixValid;
                try { oldMatrixValid = frame.GetSizeCorrectionMatrix().IsValid; }
                catch (InvalidOperationException) { oldMatrixValid = false; }
                if (oldMatrixValid)
                    ApplyCorrectionMatrix(candidate, new SizeCorrectionMatrix());
                else
                {
                    // 损坏的旧参数无法求逆；仍允许初始化，保留框供用户重新调整。
                    candidate.sizeCorrectionMatrix = new SizeCorrectionMatrix();
                }
                changes.Add(new KeyValuePair<ImageSet, ImageSet>(frame, candidate));
            }
            foreach (var change in changes)
                CommitCorrectionParameters(change.Key, change.Value);
            return changes.Count;
        }

        /// <summary>将指定范围恢复为单位尺寸矩阵，融合段按参数 ID 同步初始化全部相机。</summary>
        /// <param name="sender">触发范围初始化的按钮，不读取其状态。</param>
        /// <param name="e">点击事件，按只读使用。</param>
        /// <remarks>在 UI 线程修改参数，初始化完成后刷新范围内的当前结果。</remarks>
        private void correctionRangeInitButton_Click(object sender, RoutedEventArgs e)
        {
            if (isCorrectingRange || cutSet == null || cutSet.isCoefficientSharing)
                return;
            int cameraIndex = selectCamListBox.SelectedIndex;
            if (cameraIndex < 0 || cameraIndex >= cutSet.imageSet.Count || cutSet.ImageNum <= 0)
            {
                System.Windows.Forms.MessageBox.Show("请先选择检测段和相机，并配置图像数量。");
                return;
            }
            int maxImageId = cutSet.ImageNum - 1;
            int defaultImageId = Math.Min(Math.Max(0, selectPictureListBox.SelectedIndex), maxImageId);
            var rangeWindow = new WindowCopy(defaultImageId, maxImageId)
            {
                Owner = this,
                Title = _3DLaserGlueInspection.Resources.LanguageDict.RangeSizeCorrectionInit
            };
            if (rangeWindow.ShowDialog() != true)
                return;
            int startId = rangeWindow.startID, endId = rangeWindow.endID;
            if (startId < 0 || endId > maxImageId || startId > endId)
            {
                System.Windows.Forms.MessageBox.Show($"图像 ID 必须在 0～{maxImageId} 之间，且起始 ID 不能大于终止 ID。");
                return;
            }
            try
            {
                isCorrectingRange = true;
                visionSettingsGrid.IsEnabled = false;
                bool fusion = cutSet.UseLaserSectionFusion;
                int count;
                if (fusion)
                {
                    SaveOriginalImageRegions(true);
                    SetFusionCorrectionMatrix(cutSet, startId, endId, new SizeCorrectionMatrix());
                    count = endId - startId + 1;
                }
                else
                    count = InitializeCorrectionFrames(cutSet.imageSet[cameraIndex], startId, endId);
                isAlter = true;
                correctionRangeStatusText.Text = $"已初始化 {count} 张";
                string summary = $"局部图片矫正初始化完成（图像 ID {startId}～{endId}）：共 {count} 张。";
                // 仅刷新范围内的当前图片，不切换选中项，也不依赖采集图像或机器人位姿。
                if (imageSet != null && selectPictureListBox.SelectedIndex >= startId
                    && selectPictureListBox.SelectedIndex <= endId)
                {
                    resultData = new Data();
                    ShowCorrectionRatios(imageSet);
                    RefreshCorrectionBaseLineRegions();
                    if (fusion)
                    {
                        isCorrectingRange = false;
                        if (GetAlignedImageId(cutSetListBox.SelectedIndex, 0, selectPictureListBox.SelectedIndex) >= 0)
                            ShowFusionInspectionResult();
                    }
                    else if (hImage != null && currentRobotPose != null)
                    {
                        try { runButton_Click2(null, null); }
                        catch (Exception ex) { summary += "\r\n参数已初始化，但当前图片重检失败：" + ex.Message; }
                    }
                }
                System.Windows.Forms.MessageBox.Show(summary);
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(ex.Message);
            }
            finally
            {
                isCorrectingRange = false;
                visionSettingsGrid.IsEnabled = true;
            }
        }

        /// <summary>恢复当前矩阵或共享范围的单位尺寸矩阵，融合段同步全部相机并刷新投影结果。</summary>
        /// <param name="sender">触发初始化的按钮，不读取其状态。</param>
        /// <param name="e">点击事件，按只读使用。</param>
        /// <remarks>在 UI 线程处理，缺少采集图像时仍可初始化参数。</remarks>
        private void correctionInitButton_Click(object sender, RoutedEventArgs e)
        {
            if (isCorrectingRange || cutSet == null || imageSet == null)
                return;
            try
            {
                if (cutSet.UseLaserSectionFusion)
                {
                    SaveOriginalImageRegions(true);
                    int parameter = selectPictureListBox.SelectedIndex;
                    SetFusionCorrectionMatrix(cutSet, cutSet.isCoefficientSharing ? 0 : parameter,
                        cutSet.isCoefficientSharing ? cutSet.ImageNum - 1 : parameter, new SizeCorrectionMatrix());
                    isAlter = true;
                    ShowCorrectionRatios(imageSet);
                    if (GetAlignedImageId(cutSetListBox.SelectedIndex, 0, parameter) >= 0)
                        ShowFusionInspectionResult();
                    System.Windows.Forms.MessageBox.Show("矫正初始化成功");
                    return;
                }
                var frames = cutSet.isCoefficientSharing
                    ? cutSet.imageSet[selectCamListBox.SelectedIndex] : new List<ImageSet> { imageSet };
                InitializeCorrectionFrames(frames, 0, frames.Count - 1);
                isAlter = true;
                resultData = new Data();
                ShowCorrectionRatios(imageSet);
                RefreshCorrectionBaseLineRegions();
                if (hImage != null && currentRobotPose != null)
                    runButton_Click2(null, null);
                System.Windows.Forms.MessageBox.Show("矫正初始化成功");
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(ex.Message);
            }
        }

        private void imageCleanupHourComboBox_SelectionChanged()
        {

        }
    }
}

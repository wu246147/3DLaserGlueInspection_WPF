//using HalconDotNet;
using _3DLaserGlueInspection.subForm;
using Newtonsoft.Json;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media.Media3D;
using System.Xml.Serialization;
using Wpf_Replace_halcon;

namespace _3DLaserGlueInspection
{
    using Newtonsoft.Json;
    using System.Runtime.Serialization;
    using System.Windows;
    using System.Windows.Documents;

    public class ProjectionMapperPersistence
    {
        public static void SaveToFile(double[,] matrix, string filePath)
        {
            int rows = matrix.GetLength(0);
            int cols = matrix.GetLength(1);

            double[][] jagged = new double[rows][];
            for (int i = 0; i < rows; i++)
            {
                jagged[i] = new double[cols];
                for (int j = 0; j < cols; j++)
                    jagged[i][j] = matrix[i, j];
            }

            string json = JsonConvert.SerializeObject(jagged, Formatting.Indented);
            File.WriteAllText(filePath, json);
        }

        public static double[,] LoadFromFile(string filePath)
        {
            string json = File.ReadAllText(filePath);
            double[][] jagged = JsonConvert.DeserializeObject<double[][]>(json);

            int rows = jagged.Length;
            int cols = jagged[0].Length;
            double[,] matrix = new double[rows, cols];

            for (int i = 0; i < rows; i++)
                for (int j = 0; j < cols; j++)
                    matrix[i, j] = jagged[i][j];

            return matrix;
        }
    }

    /// <summary>
    /// 基于轨迹弧长参数化的 3D→2D 映射。
    /// 不拟合投影矩阵，不需要中间点一一对应，只要求首尾对应。
    /// </summary>
    public class ProjectionMapper
    {
        private List<double[]> _pts3D;   // 3D 轨迹点
        private List<double[]> _pts2D;   // 2D 轨迹点
        private double[] _t3D;           // 3D 弧长参数 [0,1]
        private double[] _t2D;           // 2D 弧长参数 [0,1]
        private bool _ready;

        // ══════════════════════════════════════════════════════
        //  公开方法
        // ══════════════════════════════════════════════════════

        public List<double[]> get3DPoint()
        {
            return _pts3D;
        }

        public List<double[]> getMapping2DPoint()
        {
            if(!_ready)
                throw new InvalidOperationException(_3DLaserGlueInspection.Resources.LanguageDict.CalibrateRequired);
            return To2D(_pts3D);
        }


        public List<double[]> get2DPoint()
        {
            return _pts2D;
        }


        public bool isCalib()
        {
            return _ready;
        }

        /// <summary>
        /// 标定：传入 3D 轨迹和 2D 轨迹（首尾自动对应）。
        /// </summary>
        public void Calibrate(List<double[]> pose3D, double[] controlRows, double[] controlCols)
        {
            if (pose3D == null || pose3D.Count < 2)
                throw new ArgumentException(_3DLaserGlueInspection.Resources.LanguageDict.Pose3DAtLeastTwoPoints);
            if (controlRows == null || controlCols == null || controlRows.Length < 2)
                throw new ArgumentException(_3DLaserGlueInspection.Resources.LanguageDict.ControlRowsColsAtLeastTwoPoints);
            if (controlRows.Length != controlCols.Length)
                throw new ArgumentException(_3DLaserGlueInspection.Resources.LanguageDict.ControlRowsColsLengthMismatch);

            // 构建 2D 点列表 (x, y) = (col, row)
            _pts2D = new List<double[]>(controlRows.Length);
            for (int i = 0; i < controlRows.Length; i++)
                _pts2D.Add(new double[] { controlCols[i], controlRows[i] });

            _pts3D = new List<double[]>(pose3D);

            // 分别做弧长参数化
            _t3D = ComputeArcLength(_pts3D);
            _t2D = ComputeArcLength(_pts2D);

            _ready = true;
        }


        /// <summary>
        /// 将一个 3D 点映射到 2D 坐标。
        /// 通过在 3D 轨迹上找最近点获取弧长参数，再在 2D 轨迹上插值。
        /// </summary>
        public double[] To2D(double[] point3D)
        {
            if (!_ready)
                throw new InvalidOperationException(_3DLaserGlueInspection.Resources.LanguageDict.CalibrateRequired);
            if (point3D == null || point3D.Length < 3)
                throw new ArgumentException(_3DLaserGlueInspection.Resources.LanguageDict.Point3DAtLeastThreeElements);

            // 1. 在 3D 轨迹上找最近点，得到弧长参数 t
            int nearestIdx = FindNearestIndex(point3D, _pts3D);
            double t = _t3D[nearestIdx];

            // 2. 用 t 在 2D 轨迹上插值
            return Interpolate2D(t, _t2D, _pts2D);
        }

        /// <summary>
        /// 批量映射。
        /// </summary>
        public List<double[]> To2D(List<double[]> points3D)
        {
            var result = new List<double[]>(points3D.Count);
            foreach (var p in points3D)
                result.Add(To2D(p));
            return result;
        }

        // ══════════════════════════════════════════════════════
        //  序列化（Newtonsoft.Json）
        // ══════════════════════════════════════════════════════

        /// <summary>
        /// 保存标定数据到文件。
        /// </summary>
        public bool SaveToFile(string filePath)
        {
            try
            {
                if (!_ready)
                    return false;

                var data = new MapperData
                {
                    Pts3D = _pts3D,
                    Pts2D = _pts2D,
                    T3D = _t3D,
                    T2D = _t2D
                };

                string json = JsonConvert.SerializeObject(data, Formatting.Indented);
                File.WriteAllText(filePath, json);
                }
            catch (Exception ex)
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// 从文件恢复标定数据。
        /// </summary>
        public bool LoadFromFile(string filePath)
        {
            try
            {
                string json = File.ReadAllText(filePath);
                var data = JsonConvert.DeserializeObject<MapperData>(json);

                _pts3D = data.Pts3D;
                _pts2D = data.Pts2D;
                _t3D = data.T3D;
                _t2D = data.T2D;
                _ready = true;
            }
            catch (Exception ex)
            {
                return false;
            }
            return true;
        }

        // ══════════════════════════════════════════════════════
        //  内部方法
        // ══════════════════════════════════════════════════════

        /// <summary>
        /// 计算点序列的归一化弧长参数 [0, 1]。
        /// </summary>
        private double[] ComputeArcLength(List<double[]> pts)
        {
            int n = pts.Count;
            double[] cum = new double[n];
            int dim = Math.Min(pts[0].Length, 3);

            for (int i = 1; i < n; i++)
            {
                double sumSq = 0.0;
                for (int d = 0; d < dim; d++)
                {
                    double diff = pts[i][d] - pts[i - 1][d];
                    sumSq += diff * diff;
                }
                cum[i] = cum[i - 1] + Math.Sqrt(sumSq);
            }

            double total = cum[n - 1];
            double[] t = new double[n];

            if (total < 1e-12)
            {
                // 所有点重合，均匀分布
                for (int i = 0; i < n; i++)
                    t[i] = (n > 1) ? (double)i / (n - 1) : 0.0;
            }
            else
            {
                for (int i = 0; i < n; i++)
                    t[i] = cum[i] / total;
            }

            return t;
        }

        /// <summary>
        /// 在点序列上按弧长参数 t 线性插值。
        /// </summary>
        private double[] Interpolate2D(double t, double[] tVals, List<double[]> pts)
        {
            int n = tVals.Length;

            // 边界处理
            if (t <= tVals[0])
                return new double[] { pts[0][0], pts[0][1] };
            if (t >= tVals[n - 1])
                return new double[] { pts[n - 1][0], pts[n - 1][1] };

            // 查找 t 所在的区间 [tVals[i], tVals[i+1]]
            for (int i = 0; i < n - 1; i++)
            {
                if (t >= tVals[i] && t <= tVals[i + 1])
                {
                    double segLen = tVals[i + 1] - tVals[i];
                    double alpha = (segLen < 1e-12) ? 0.0 : (t - tVals[i]) / segLen;

                    return new double[]
                    {
                    pts[i][0] + alpha * (pts[i + 1][0] - pts[i][0]),
                    pts[i][1] + alpha * (pts[i + 1][1] - pts[i][1])
                    };
                }
            }

            return new double[] { pts[n - 1][0], pts[n - 1][1] };
        }

        /// <summary>
        /// 在点列表中找距 query 最近的点，返回索引。
        /// </summary>
        private int FindNearestIndex(double[] query, List<double[]> pts)
        {
            int bestIdx = 0;
            double bestDist = double.MaxValue;

            for (int i = 0; i < pts.Count; i++)
            {
                double dist = DistanceSq(query, pts[i]);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        private double DistanceSq(double[] a, double[] b)
        {
            int dim = Math.Min(a.Length, b.Length);
            double sum = 0.0;
            for (int d = 0; d < dim; d++)
            {
                double diff = a[d] - b[d];
                sum += diff * diff;
            }
            return sum;
        }

        // ══════════════════════════════════════════════════════
        //  序列化数据结构
        // ══════════════════════════════════════════════════════

        private class MapperData
        {
            public List<double[]> Pts3D { get; set; }
            public List<double[]> Pts2D { get; set; }
            public double[] T3D { get; set; }
            public double[] T2D { get; set; }
        }
    }

    public class Vision
    {
        private const string DllName = "dll\\RaivasAlgTransform.dll"; // Replace with the actual DLL 
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        ///pose转旋转矩阵
        public static extern int poseToHomMat3d(int PoseType, double x, double y, double z, double rx, double ry, double rz, IntPtr transformMat);


        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        ///旋转矩阵转pose
        public static extern int HomMat3dToPose(int PoseType, out double x, out double y, out double z, out double rx, out double ry, out double rz, IntPtr transformMat);


        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        ///坐标映射

        public static extern int affineTransPoint3d(IntPtr srcPoints, IntPtr transformMat, IntPtr transformPoints,bool isDebug = false);
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        ///图像坐标转相机坐标

        public static extern int imagePointsToWorldPlane(double Focus, double Kappa, double CamSx, double CamSy, double CamCx, double CamCy,
        int PoseType, double PoseX, double PoseY, double PoseZ, double PoseRx, double PoseRy, double PoseRz,
        IntPtr srcPoints, IntPtr transformPoints);

        /// <summary>将去畸变后的像素反投影至当前相机的激光平面，并将交点转换到涂胶中心坐标系。</summary>
        /// <param name="imageX">去畸变后的整幅传感器列坐标，单位为像素。</param>
        /// <param name="imageY">去畸变后的整幅传感器行坐标，单位为像素。</param>
        /// <param name="centerToCam1">中心坐标系到参考相机的 4×4 齐次变换矩阵的原生 cv::Mat 指针。</param>
        /// <param name="camToCam1">当前相机到参考相机的 4×4 齐次变换矩阵的原生 cv::Mat 指针。</param>
        /// <param name="lightToCam">激光平面到当前相机的 4×4 齐次变换矩阵的原生 cv::Mat 指针。</param>
        /// <param name="cameraMatrix">3×3 针孔内参矩阵的原生 cv::Mat 指针，像素焦距须为正，主点单位为像素。</param>
        /// <param name="centerX">成功时返回交点在中心坐标系下的 X 值，单位为米。</param>
        /// <param name="centerY">成功时返回交点在中心坐标系下的 Y 值，单位为米。</param>
        /// <param name="centerZ">成功时返回交点在中心坐标系下的 Z 值，单位为米。</param>
        /// <returns>成功返回 0；标定无效或射线与光平面没有有效交点时返回 -1，此时输出值不可用。</returns>
        /// <exception cref="DllNotFoundException">找不到原生算法库或其依赖项时抛出。</exception>
        /// <exception cref="EntryPointNotFoundException">原生算法库未导出单点转换函数时抛出。</exception>
        /// <exception cref="BadImageFormatException">原生算法库与进程架构不兼容时抛出。</exception>
        /// <remarks>矩阵指针均不能为空，数据须为单通道浮点数。矩阵由调用方持有，须在同步调用结束前保持有效。</remarks>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int imagePointToCenter(double imageX, double imageY, IntPtr centerToCam1,
            IntPtr camToCam1, IntPtr lightToCam, IntPtr cameraMatrix, out double centerX, out double centerY, out double centerZ);

        /// <summary>
        /// 按相机的除法畸变模型修正点击像素，再调用原生库求射线与光平面的交点及其中心坐标系 Z 值。
        /// </summary>
        /// <param name="imageX">含采集偏移的整幅传感器列坐标，单位为像素。</param>
        /// <param name="imageY">含采集偏移的整幅传感器行坐标，单位为像素。</param>
        /// <param name="camera">当前相机的内参，焦距单位为米，像元尺寸单位为米每像素，畸变系数单位为平方米的倒数。</param>
        /// <param name="lightToCam">激光平面到当前相机的 4×4 齐次变换矩阵，平移量单位为米。</param>
        /// <param name="camToCam1">当前相机到参考相机的 4×4 齐次变换矩阵，平移量单位为米。</param>
        /// <param name="centerToCam1">中心坐标系到参考相机的 4×4 齐次变换矩阵，平移量单位为米。</param>
        /// <param name="centerZ">成功时返回中心坐标系的 Z 值，单位为米。失败时该值不可用。</param>
        /// <returns>得到有效交点时返回 true。缺少标定、像元尺寸无效、畸变修正无效或原生库拒绝该点时返回 false。</returns>
        /// <exception cref="DllNotFoundException">找不到原生算法库或其依赖项时抛出。</exception>
        /// <exception cref="EntryPointNotFoundException">加载的原生算法库版本缺少单点转换入口时抛出。</exception>
        /// <exception cref="BadImageFormatException">原生算法库与当前进程的架构不兼容时抛出。</exception>
        /// <exception cref="OpenCvSharpException">创建相机内参矩阵失败时抛出。</exception>
        /// <remarks>临时内参矩阵在本方法中释放。调用期间标定数据须保持有效，调用方不得并发修改或释放。</remarks>
        internal static bool TryGetImagePointCenterZ(double imageX, double imageY, CameraParameters camera,
            Mat lightToCam, Mat camToCam1, Mat centerToCam1, out double centerZ)
        {
            centerZ = double.NaN;
            if (camera == null || !(camera.Sx > 0) || !(camera.Sy > 0)
                || lightToCam == null || lightToCam.IsDisposed || lightToCam.Empty()
                || camToCam1 == null || camToCam1.IsDisposed || camToCam1.Empty()
                || centerToCam1 == null || centerToCam1.IsDisposed || centerToCam1.Empty())
                return false;

            // 畸变系数作用于传感器上的米制坐标。修正后再还原为原生接口需要的像素坐标。
            double offsetX = imageX - camera.Cx;
            double offsetY = imageY - camera.Cy;
            double sensorX = offsetX * camera.Sx;
            double sensorY = offsetY * camera.Sy;
            double divisor = 1 + camera.Kappa * (sensorX * sensorX + sensorY * sensorY);
            if (!(divisor > 0) || double.IsInfinity(divisor))
                return false;

            HMatrixTransform.getInternalReferenceMat(camera, out Mat cameraMatrix, out Mat distortionCoefficients);
            using (cameraMatrix)
            using (distortionCoefficients)
            {
                // 原生接口内部按当前相机 → 参考相机 → 涂胶中心的顺序变换交点。
                int status = imagePointToCenter(camera.Cx + offsetX / divisor, camera.Cy + offsetY / divisor,
                    centerToCam1.CvPtr, camToCam1.CvPtr, lightToCam.CvPtr, cameraMatrix.CvPtr,
                    out _, out _, out double z);
                GC.KeepAlive(centerToCam1);
                GC.KeepAlive(camToCam1);
                GC.KeepAlive(lightToCam);
                if (status != 0 || double.IsNaN(z) || double.IsInfinity(z))
                    return false;
                centerZ = z;
                return true;
            }
        }


        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "transform7HomMat3dN")]
        /// Seven-parameter pose calibration; poseTypes and r7Poses are contiguous buffers.
        public static extern int transform7HomMat3dN(
            int poseCount,
            IntPtr poseTypes,
            IntPtr r7Poses,
            double axisX,
            double axisY,
            double axisZ,
            IntPtr transformMatBm,
            IntPtr transformMatMc);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "predict7HomMat3d")]
        /// Predict a seven-parameter pose from calibration matrices and a rotation axis.
        public static extern int predict7HomMat3d(
            IntPtr transformMatBm,
            IntPtr transformMatMc,
            double rotationAngle,
            double axisX,
            double axisY,
            double axisZ,
            IntPtr r7Mat);
        private const string DllName2 = "dll\\RaivasAlgGB.dll"; // Replace with the actual DLL 

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///激光提取函数
        public static extern int thinning(IntPtr inputMat, IntPtr outImage, IntPtr outPointMat);

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///激光提取函数,亚像素
        public static extern int thinningD(IntPtr inputMat, IntPtr outImage, IntPtr outPointMat, int min_thre, int min_width = 1);

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]

        ///激光提取函数,稳定版
        public static extern int thinningH(IntPtr inputMat, IntPtr outImage, IntPtr outPointMat, int min_thre, int min_width = 1);

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///thinningF：基于 thinningH 的候选提取和轨迹跟踪流程，
        /// 在候选生成阶段增加反射噪声的方向过滤。
        public static extern int thinningF(IntPtr inputMat, IntPtr outImage, IntPtr outPointMat, int min_thre, int min_width = 1);

        [DllImport(DllName2, CallingConvention = CallingConvention.StdCall)]
        ///激光提取函数，默认局部灰度差为1，辅助追踪轮廓可选
        public static extern int thinningL(IntPtr inputMat, IntPtr outImage, IntPtr outPointMat, double minContrast = 1.0, IntPtr trackingProfile = default(IntPtr));

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///获取矩形框内的点
        public static extern int GetPointsInRotatedRect(IntPtr laserPoints,IntPtr selectLaserPoints, double centerX, double centerY, double width, double height, double angle
            );

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///直线拟合
        public static extern int ransacFitLineFast(IntPtr pts, out double item0,
            out double item1,
            out double item2,
            out double item3,
            float distThresh = 10.0f,   // 内点距离阈值（像素）
            int maxIter = 100,        // 最大迭代
            double conf = 0.999);

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///基于基准面的点过滤，可以过滤海绵条
        public static extern int FilterPointsByLine(
                IntPtr inputPoints,
                double item0,
                double item1,
                double item2,
                double item3,
                double lineDistThre,
                IntPtr filteredPoints);

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///删除相对基准面的距离位于上下限闭区间内的点
        public static extern int FilterPointsByLineRange(
                IntPtr inputPoints,
                double item0,
                double item1,
                double item2,
                double item3,
                double lowerDist,
                double upperDist,
                IntPtr filteredPoints);

        /// <summary>按相对基准线的最高点保留左侧（1）或右侧（2）涂胶点。</summary>
        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        public static extern int FilterGluePointsBySide(
            IntPtr inputPoints, double item0, double item1, double item2, double item3,
            int keepSide, IntPtr filteredPoints);

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///基于基准面的涂胶检测
        public static extern int glueDet(
            IntPtr inputPoints,
            double item0,
            double item1,
            double item2,
            double item3,
            out bool existGlue,
            out double centerX,
            out double centerY,
            out double phi,
            out double width,
            out double height,
            out double maxArea,
            IntPtr regionBig,
            IntPtr regionRect);



        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///单帧检测

        public static extern int singleFrameDet(IntPtr inputPointMat, out bool existGlue, out double centerX, out double centerY,
            out double phi, out double width, out double height, out double maxArea, IntPtr outMaxRegion, IntPtr outRegionRectangle2, bool angleProcess = true, bool isDebug = false);

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///离散滤波

        public static extern int trajectoryDiscreteFilter(IntPtr inputPointMat, double distThre, int segmentalThre, IntPtr pointsFilterMat, bool isDebug = false);

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///将多段线划分成指定点数的线段

        public static extern int dividePolyline(IntPtr polyline, int divideCout, IntPtr dividedPoints);

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///3d点云切割成2d图片

        public static extern int pointCloudCutAll(IntPtr pointCloud, IntPtr robotPose, double xSize, double ySize, double zSize, double scale_size, double offset_z, IntPtr[] cutImgsPtr);

        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///3d点云切割成2d图片

        public static extern int pointCloudCutSingle(IntPtr pointCloud, IntPtr robotPose,int poseID, double xSize, double ySize, double zSize, double scale_size, double offset_z, IntPtr cutImg);


        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        ///激光提取函数，对3d数据进行处理

        public static extern int thinning3d(IntPtr img, IntPtr thinn, IntPtr pointsMat);

        /// <summary>
        /// 在调用方指定的参考坐标系中，将两点的移动方向和选定的相机轴投影到同一个坐标平面，计算投影后的夹角。
        /// </summary>
        /// <param name="robotPose">
        /// 指向 2×7、CV_64FC1 的 Mat。第 0 行是起点，第 1 行是终点，每行依次是 x、y、z、rx、ry、rz、PoseType。
        /// 两行的平移必须属于同一参考坐标系并使用相同长度单位，移动方向由终点减起点得到。
        /// 只提供轨迹点时，旋转列填 0，PoseType 列填 2。
        /// </param>
        /// <param name="Cam2Tool">
        /// 指向 4×4、CV_64FC1 的 Mat，表示相机坐标系到上述参考坐标系的齐次变换。
        /// 旋转部分的三列分别给出相机 X、Y、Z 轴在参考坐标系中的方向，平移不参与夹角计算。
        /// </param>
        /// <param name="axisType">选取相机坐标轴，0 为 X，1 为 Y，2 为 Z。</param>
        /// <param name="planeType">选取参考坐标系的投影平面，0 为 XY，1 为 XZ，2 为 YZ。</param>
        /// <param name="angle">输出 0 到 180 度的夹角。任一方向在所选平面上的投影为零时，可能输出 NaN。</param>
        /// <returns>原生接口状态码，0 表示调用完成。调用方仍需检查输出角度是否有效。</returns>
        /// <remarks>
        /// 对中心坐标系的 XY 平面求角时，两个位置和相机变换均须先表示在同一个中心坐标系中。
        /// 两个指针对应的 Mat 由调用方持有，在同步调用返回前须保持有效且不可变。
        /// </remarks>
        [DllImport(DllName2, CallingConvention = CallingConvention.Cdecl)]
        public static extern int robotAndCamVectorAngle(IntPtr robotPose, IntPtr Cam2Tool, int axisType, int planeType, out double angle);

        /// <summary>
        /// 在当前帧传感器中心坐标系中，计算相机 Z 轴与传感器中心移动方向在 XY 平面上的投影夹角。
        /// 眼在手上以机器人基座为参考，眼在手外以随工件移动的法兰为参考。
        /// </summary>
        /// <param name="CamHandEyeType">手眼模式，0 为眼在手上，其他值按眼在手外计算。</param>
        /// <param name="CamToCam1">当前相机到主相机的 4×4 齐次变换矩阵。</param>
        /// <param name="CenterToCam1">传感器中心到主相机的 4×4 齐次变换矩阵。</param>
        /// <param name="Cam1ToBase">主相机到机器人基座的 4×4 齐次变换矩阵，仅眼在手外使用。</param>
        /// <param name="CamToTool">当前相机到机器人法兰的 4×4 齐次变换矩阵，仅眼在手上使用。</param>
        /// <param name="robotPose">当前帧法兰在机器人基座下的位姿，按其 PoseType 解释姿态角。</param>
        /// <param name="lastRobotPose">上一帧法兰在机器人基座下的位姿，用于确定中心位移的起点。</param>
        /// <param name="user3DShowControl_V">可为空。传入时在其 UI 线程上刷新相机坐标轴和前后两个中心点。</param>
        /// <returns>用于尺寸补偿的 0 到 90 度夹角。任一投影方向长度接近零时返回 NaN。</returns>
        /// <exception cref="InvalidOperationException">原生接口转换机器人位姿或计算夹角失败。</exception>
        /// <remarks>
        /// 标定矩阵为 CV_64FC1，矩阵平移和机器人位置均以米为单位。当前模式所需的标定和两帧位姿须有效。
        /// 输入矩阵由调用方持有，调用期间不得修改或释放。
        /// </remarks>
        public static double GetRobotAndCamAngle(int CamHandEyeType, Mat CamToCam1, Mat CenterToCam1,
            Mat Cam1ToBase, Mat CamToTool, PoseParameters robotPose, PoseParameters lastRobotPose,
            User3DShowControl_V user3DShowControl_V = null)
        {
            bool eyeInHand = CamHandEyeType == 0;
            using (Mat previousToolToBase = new Mat())
            using (Mat currentToolToBase = new Mat())
            using (Mat cam1ToCenter = CenterToCam1.Inv())
            using (Mat camToCenter = cam1ToCenter * CamToCam1)
            {
                if (poseToHomMat3d(lastRobotPose.PoseType, lastRobotPose.x, lastRobotPose.y, lastRobotPose.z,
                        lastRobotPose.rx, lastRobotPose.ry, lastRobotPose.rz, previousToolToBase.CvPtr) != 0
                    || poseToHomMat3d(robotPose.PoseType, robotPose.x, robotPose.y, robotPose.z,
                        robotPose.rx, robotPose.ry, robotPose.rz, currentToolToBase.CvPtr) != 0)
                {
                    throw new InvalidOperationException("计算相机夹角时，机器人位姿转换失败。");
                }

                // 眼在手上，中心固定在法兰上；眼在手外，中心固定在基座上，取其相对工件（法兰）的运动。
                // 眼在手外使用相反的法兰变换顺序，将上一帧的中心位置换算到当前帧的中心坐标系。
                using (Mat centerToCam = eyeInHand ? (Mat)camToCenter.Inv() : null)
                using (Mat centerToMount = eyeInHand ? CamToTool * centerToCam : Cam1ToBase * CenterToCam1)
                using (Mat mountToCenter = centerToMount.Inv())
                using (Mat baseToTool = eyeInHand ? currentToolToBase.Inv() : previousToolToBase.Inv())
                using (Mat previousMountToCurrent = eyeInHand ? baseToTool * previousToolToBase : currentToolToBase * baseToTool)
                using (Mat previousCenterToMount = previousMountToCurrent * centerToMount)
                using (Mat previousCenterToCurrent = mountToCenter * previousCenterToMount)
                {
                    double previousX = previousCenterToCurrent.At<double>(0, 3);
                    double previousY = previousCenterToCurrent.At<double>(1, 3);
                    double previousZ = previousCenterToCurrent.At<double>(2, 3);

                    if (user3DShowControl_V != null)
                    {
                        HomMat3dToPose(2, out double x, out double y, out double z,
                            out double rx, out double ry, out double rz, camToCenter.CvPtr);
                        user3DShowControl_V.ClearPointCloud();
                        user3DShowControl_V.RefreshOn(100, true);
                        try
                        {
                            user3DShowControl_V.AddCoord(x, y, z, rx, ry, rz, 0.1);
                            user3DShowControl_V.AddPoint(previousX, previousY, previousZ, 0);
                            user3DShowControl_V.AddPoint(0, 0, 0, 4);
                            user3DShowControl_V.RefreshPoints();
                        }
                        finally
                        {
                            user3DShowControl_V.RefreshOFF();
                        }
                    }

                    // 阈值用于排除矩阵运算残差，分别对应 1e-12 米的中心位移和 1e-12 的单位轴投影长度。
                    const double minimumProjectedLengthSquared = 1e-24;
                    double cameraZX = camToCenter.At<double>(0, 2);
                    double cameraZY = camToCenter.At<double>(1, 2);
                    if (previousX * previousX + previousY * previousY <= minimumProjectedLengthSquared
                        || cameraZX * cameraZX + cameraZY * cameraZY <= minimumProjectedLengthSquared)
                    {
                        return double.NaN;
                    }

                    using (Mat centerPoses = Mat.Zeros(2, 7, MatType.CV_64FC1))
                    {
                        // 第 0 行为上一帧中心，第 1 行为当前中心原点。两行用零旋转，让 DLL 直接使用中心坐标系。
                        centerPoses.At<double>(0, 0) = previousX;
                        centerPoses.At<double>(0, 1) = previousY;
                        centerPoses.At<double>(0, 2) = previousZ;
                        centerPoses.At<double>(0, 6) = 2;
                        centerPoses.At<double>(1, 6) = 2;
                        int status = robotAndCamVectorAngle(centerPoses.CvPtr, camToCenter.CvPtr, 2, 0, out double angle);
                        if (status != 0)
                        {
                            throw new InvalidOperationException($"计算相机夹角失败，原生接口返回 {status}。");
                        }

                        // 尺寸补偿取夹角余弦。将反向运动的钝角折算为锐角，避免宽度比例为负数。
                        return angle > 90 ? 180 - angle : angle;
                    }
                }
            }
        }

        /// <summary>
        /// 将中心平面投影夹角转为轮廓和基准线共用的 X 向尺寸比例。角度缺失时沿用原始尺寸。
        /// </summary>
        /// <param name="angle">有效角度为 0 到 90 度，NaN 表示无法确定投影夹角。</param>
        /// <returns>有效角度的余弦，角度无效时返回 1。</returns>
        internal static double GetRobotAndCamAngleScale(double angle)
        {
            return angle >= 0 && angle <= 90 ? Math.Cos(angle * (Math.PI / 180)) : 1;
        }
        //public static double scaleSize = 10; //表示计算过程中的点云放缩因子，1时单位为1mm，10时单位为100um，100时单位为10um

        ////后面开放一下这几个参数 这个是用多个相机进行点云合成，然后再用点云投影成平面时，才需要用到的参数，分别指xyz的范围。目前不用多个相机融合，因此不用到
        //public static double xSize = 0.02;
        //public static double ySize = 0.02;
        //public static double offset_z = 0.235;
        //public static double zSize = 0.002;

        public static double xSize = 0.025;
        public static double ySize = 0.04;
        public static double zSize = 0.004;
        public static double offset_z = -0.010;


        /// <summary>
        /// 获取激光位置
        /// </summary>
        /// <param name="Image"></param>
        /// <param name="minThreshold"></param>
        /// <param name="outlinePoints"></param>
        /// <param name="offsetX"></param>
        /// <param name="offsetY"></param>
        public static void getLaserPosition(Mat Image, double minThreshold,int laserMinWidth, out Mat outlinePoints, int offsetX = 0, int offsetY = 0)
        {
            outlinePoints = new Mat();
            using (Mat outImage = new Mat())
            {
                // thinningL 使用默认局部灰度差 1.0，无最小线宽参数；保留旧入参以兼容调用方。
                thinningL(Image.CvPtr, outImage.CvPtr, outlinePoints.CvPtr);
            }

            ////添加
            //Vision.printPoint(outlinePoints, "outlinePoints");
            //Console.WriteLine($"outlinePoints:\r\n");

            //for (int i = 0; i < outlinePoints.Rows; i++)
            //{
            //    Console.WriteLine($"x:{outlinePoints.At<double>(i, 0)}");
            //    Console.WriteLine($"y:{outlinePoints.At<double>(i, 1)},\r\n");

            //}
            //thinningD(Image.CvPtr, outImage.CvPtr, outlinePoints.CvPtr);
            //Console.WriteLine($"Image type:{Image.Type()}.");
            //Console.WriteLine($"outImage type:{outImage.Type()}.");


            if (offsetX != 0)
            {
                for (int i = 0; i < outlinePoints.Rows; i++)
                {
                    outlinePoints.At<double>(i, 0) += offsetX;
                    //Console.WriteLine($"outlinePoints .At<double>(i, 0):{outlinePoints.At<double>(i, 0)}.");
                }
            }
            if (offsetY != 0)
            {
                for (int i = 0; i < outlinePoints.Rows; i++)
                {
                    outlinePoints.At<double>(i, 1) += offsetY;
                    //Console.WriteLine($"outlinePoints .At<double>(i, 1):{outlinePoints.At<double>(i, 1)}.");

                }
            }

            //Cv2.NamedWindow("Image", WindowFlags.Normal);
            //Cv2.ImShow("Image", Image);
            //Cv2.NamedWindow("outImage", WindowFlags.Normal);
            //Cv2.ImShow("outImage", outImage);
            //Cv2.WaitKey(0);
            //showMatPoint(outlinePoints, "imagePoints");

        }

        public static void showMatPoint(Mat Points, string windowName)
        {
            //显示
            double imgW = 0;
            double imgH = 0;
            for (int i = 0; i < Points.Rows; i++)
            {
                double x = Points.At<double>(i, 0);
                double y = Points.At<double>(i, 1);
                imgW = Math.Max(x, imgW);
                imgH = Math.Max(y, imgH);
            }
            Mat imgShow = Mat.Zeros((int)imgH + 1, (int)imgW + 1, MatType.CV_8UC1);
            for (int i = 0; i < Points.Rows; i++)
            {
                double x = Points.At<double>(i, 0);
                double y = Points.At<double>(i, 1);
                imgShow.At<byte>((int)y, (int)x) = 255;
            }
            Cv2.NamedWindow(windowName, WindowFlags.Normal);
            Cv2.ImShow(windowName, imgShow);
            Cv2.WaitKey(0);
            Cv2.DestroyAllWindows();

        }



        /// <summary>
        /// 输入像素坐标，输出物理坐标xy
        /// </summary>
        public static void GetXY(CameraParameters hCamPar, PoseParameters hWorldPose, Mat srcPoints, out Mat transformPoints, bool flipX = false, bool flipY = false)
        {
            transformPoints = new Mat();

            //hCamPar.ImagePointsToWorldPlane(hWorldPose, new HTuple(ys), new HTuple(xs), "m", out hx, out hy);


            imagePointsToWorldPlane(hCamPar.Focus, hCamPar.Kappa, hCamPar.Sx, hCamPar.Sy, hCamPar.Cx, hCamPar.Cy, hWorldPose.PoseType, hWorldPose.x, hWorldPose.y, hWorldPose.z,
                hWorldPose.rx, hWorldPose.ry, hWorldPose.rz, srcPoints.CvPtr, transformPoints.CvPtr);

            if (flipX)
            {
                for (int i = 0; i < transformPoints.Cols; i++)
                {
                    transformPoints.At<double>(0, i) *= -1;
                }
            }
            if (flipY)
            {
                for (int i = 0; i < transformPoints.Cols; i++)
                {
                    transformPoints.At<double>(1, i) *= -1;
                }
            }


        }

        /// <summary>
        /// 离散滤波
        /// </summary>
        /// <param name="srcPoints"></param>
        /// <param name="transformPoints"></param>
        /// <param name="distThre"></param>
        /// <param name="segmentalThre"></param>
        public static void TrajectoryDiscreteFilter(Mat srcPoints, out Mat transformPoints, double distThre, int segmentalThre)
        {
            transformPoints = new Mat();

            trajectoryDiscreteFilter(srcPoints.CvPtr, distThre, segmentalThre, transformPoints.CvPtr);


        }

        /// <summary>
        /// 点云切割
        /// </summary>
        /// <param name="item"></param>
        /// <param name="hCamPar"></param>
        /// <param name="LightInCam"></param>
        /// <param name="dictImage"></param>
        /// <param name="imageKey"></param>
        /// <param name="imageSet"></param>
        /// <param name="xy"></param>
        /// <param name="lightXYcut"></param>
        public static void cutLight(Mat xy, CamParam camParam, CameraParameters hCamPar,
            PoseParameters LightInCam, Mat img, ImageSet imageSet, out Mat lightXYcut)
        {
            lightXYcut = new Mat();
            int imageWidth = img.Cols;
            int imageHeight = img.Rows;

            double LeftX = imageWidth * imageSet.LeftX + camParam.OffsetX;
            double RightX = imageWidth * imageSet.RightX + camParam.OffsetX;
            double TopY = imageHeight * imageSet.TopY + camParam.OffsetY;
            double DownY = imageHeight * imageSet.DownY + camParam.OffsetY;
            List<int> idList = new List<int>();
            for (int i = 0; i < xy.Rows; i++)
            {
                double x = xy.At<double>(i, 0);
                double y = xy.At<double>(i, 1);
                if (x >= LeftX && x <= RightX && y >= TopY && y <= DownY)
                {
                    idList.Add(i);
                }
            }

            using (Mat selectXY = new Mat(idList.Count, 2, MatType.CV_64FC1))
            {
                for (int i = 0; i < idList.Count; i++)
                {
                    selectXY.At<double>(i, 0) = xy.At<double>(idList[i], 0);
                    selectXY.At<double>(i, 1) = xy.At<double>(idList[i], 1);
                }
                Vision.GetXY(hCamPar, LightInCam, selectXY, out lightXYcut);
            }
        }
        public static void cutLight(Mat xy, CamParam camParam, Mat img, ImageSet imageSet, out Mat xyCut)
        {
            int imageWidth, imageHeight;
            imageWidth = img.Cols;
            imageHeight = img.Rows;

            double LeftX = imageWidth * imageSet.LeftX + camParam.OffsetX;
            double RightX = imageWidth * imageSet.RightX + camParam.OffsetX;
            double TopY = imageHeight * imageSet.TopY + camParam.OffsetY;
            double DownY = imageHeight * imageSet.DownY + camParam.OffsetY;
            List<int> idList = new List<int>();
            for (int i = 0; i < xy.Rows; i++)
            {
                double x = xy.At<double>(i, 0);
                double y = xy.At<double>(i, 1);
                if (x >= LeftX && x <= RightX && y >= TopY && y <= DownY)
                {
                    idList.Add(i);
                }
            }
            xyCut = new Mat(idList.Count, 2, MatType.CV_64FC1);
            for (int i = 0; i < idList.Count; i++)
            {
                xyCut.At<double>(i, 0) = xy.At<double>(idList[i], 0);
                xyCut.At<double>(i, 1) = xy.At<double>(idList[i], 1);
            }
            
        }

        /// <summary>所有检测入口统一应用尺寸矩阵；旧参数自动使用 X/Y 对角矩阵。</summary>
        public static void ApplySizeCorrection(Mat points, ImageSet imageSet)
        {
            if (points == null)
                return;
            ApplySizeCorrectionMatrix(points, imageSet.GetSizeCorrectionMatrix());
        }

        /// <summary>将已确定的尺寸矩阵应用到两列轮廓点，以便点云与同坐标系的基准线使用同一矫正。</summary>
        /// <param name="points">调用方独占的两列双精度坐标矩阵，方法会原地修改，单位与 matrix 的平移项一致。</param>
        /// <param name="matrix">与轮廓同坐标系的仿射尺寸矩阵，须通过有效性校验。</param>
        /// <exception cref="InvalidOperationException">尺寸矩阵无效。</exception>
        internal static void ApplySizeCorrectionMatrix(Mat points, SizeCorrectionMatrix matrix)
        {
            matrix.Validate();
            for (int index = 0; index < points.Rows; index++)
            {
                matrix.Transform(points.At<double>(index, 0), points.At<double>(index, 1), out double x, out double y);
                //if (!SizeCorrectionMatrix.IsFinite(x) || !SizeCorrectionMatrix.IsFinite(y))
                //    throw new InvalidOperationException("矫正轮廓包含无效坐标。");
                points.At<double>(index, 0) = x;
                points.At<double>(index, 1) = y;
            }
        }

        /// <summary>
        /// 半侧归属在尺寸矫正前的坐标中判断。矩阵交叉项可能把原右侧点移到峰顶的图像左侧，
        /// 因此不能直接用矫正后的 X 分半；只将筛选结果变换回当前检测坐标。
        /// </summary>
        public static int FilterGlueSideBeforeSizeCorrection(Mat correctedPoints, ImageSet imageSet,
            double lineX, double lineY, double anchorX, double anchorY, int keepSide, Mat filteredPoints)
        {
            SizeCorrectionMatrix matrix = imageSet.GetSizeCorrectionMatrix();
            SizeCorrectionMatrix inverse = matrix.Inverse();
            using (Mat originalPoints = correctedPoints.Clone())
            using (Mat originalSidePoints = new Mat())
            {
                // 基准线方向只应用逆矩阵的线性部分，线上一点还需应用逆平移。
                double originalLineX = inverse.M00 * lineX + inverse.M01 * lineY;
                double originalLineY = inverse.M10 * lineX + inverse.M11 * lineY;
                inverse.Transform(anchorX, anchorY, out double originalAnchorX, out double originalAnchorY);
                ApplySizeCorrectionMatrix(originalPoints, inverse);
                filteredPoints.Create(0, 0, MatType.CV_64FC1);
                int status = FilterGluePointsBySide(originalPoints.CvPtr,
                    originalLineX, originalLineY, originalAnchorX, originalAnchorY, keepSide, originalSidePoints.CvPtr);
                if (status == 0 && !originalSidePoints.Empty())
                {
                    ApplySizeCorrectionMatrix(originalSidePoints, matrix);
                    originalSidePoints.CopyTo(filteredPoints);
                }
                return status;
            }
        }

        /// <summary>先在尺寸矫正前坐标拟合，再变换方向和线上一点，避免尺寸矩阵改变 RANSAC 的距离判断。</summary>
        /// <param name="correctedPoints">已完成尺寸矫正的两列双精度点集；调用期间须有效，不修改或释放。</param>
        /// <param name="imageSet">当前图片配置，提供可逆的尺寸矫正矩阵，不允许为空。</param>
        /// <param name="distanceThreshold">矫正前坐标中的拟合距离阈值，单位与点坐标一致，须为正的有限值。</param>
        /// <param name="lineX">输出矫正后单位方向向量的 X 分量；失败时为零。</param>
        /// <param name="lineY">输出矫正后单位方向向量的 Y 分量；失败时为零。</param>
        /// <param name="anchorX">输出矫正后线上一点的 X 坐标；失败时为零。</param>
        /// <param name="anchorY">输出矫正后线上一点的 Y 坐标；失败时为零。</param>
        /// <returns>成功为零；原生拟合失败时返回其状态码，变换后直线无效时返回 -1。</returns>
        /// <remarks>临时 Mat 在方法内释放；输入点集及配置不得在调用期间被其他线程修改，矩阵异常由调用方处理。</remarks>
        public static int FitBaseLineBeforeSizeCorrection(Mat correctedPoints, ImageSet imageSet, double distanceThreshold,
            out double lineX, out double lineY, out double anchorX, out double anchorY)
        {
            lineX = lineY = anchorX = anchorY = 0;
            int status = FitBaseLineBeforeSizeCorrection(correctedPoints, imageSet, distanceThreshold, out BaseLineResult line);
            if (status == 0)
            {
                lineX = line.Vx; lineY = line.Vy; anchorX = line.X; anchorY = line.Y;
            }
            return status;
        }

        /// <summary>在矫正前坐标拟合并记录内外点，再将直线和点集同步变换，供检测及设置界面共用。</summary>
        /// <param name="correctedPoints">已矫正的两列双精度点集，不修改或释放；原生算法负责检查点数。</param>
        /// <param name="imageSet">当前图片配置，提供可逆的尺寸矩阵，调用期间不得修改。</param>
        /// <param name="distanceThreshold">尺寸矫正前的正有限距离阈值，单位与点坐标一致。</param>
        /// <param name="line">输出仅属于本帧的直线及分类点快照；失败时为无效结果，不持有 Mat。</param>
        /// <returns>成功为零；失败返回原生状态码，变换后直线无效返回 -1。</returns>
        /// <remarks>不共享临时非托管资源；矩阵求逆、变换及原生调用异常向调用方传播。</remarks>
        private static int FitBaseLineBeforeSizeCorrection(Mat correctedPoints, ImageSet imageSet, double distanceThreshold,
            out BaseLineResult line)
        {
            line = null;
            SizeCorrectionMatrix matrix = imageSet.GetSizeCorrectionMatrix();
            using (Mat originalPoints = correctedPoints.Clone())
            {
                ApplySizeCorrectionMatrix(originalPoints, matrix.Inverse());
                int status = ransacFitLineFast(originalPoints.CvPtr, out double originalLineX, out double originalLineY,
                    out double originalAnchorX, out double originalAnchorY, (float)distanceThreshold);
                if (status != 0)
                {
                    line = BaseLineResult.Failure("基准线拟合失败（状态 " + status + "）。");
                    return status;
                }
                line = CreateBaseLineFitResult(originalPoints, originalLineX, originalLineY,
                    originalAnchorX, originalAnchorY, (float)distanceThreshold);
                line = TransformBaseLine(line, matrix);
                return line.IsValid ? 0 : -1;
            }
        }

        /// <summary>按最终拟合直线及原生拟合使用的距离阈值分类候选点，保留不依赖 Mat 生命周期的显示快照。</summary>
        /// <param name="points">参与本次拟合的两列双精度点集，须与直线处于同一未矫正坐标系，不修改或释放。</param>
        /// <param name="vx">拟合方向向量的 X 分量；与 vy 共同确定直线方向。</param>
        /// <param name="vy">拟合方向向量的 Y 分量；方向无效时返回失败结果。</param>
        /// <param name="x">拟合直线上一点的 X 坐标，须为有限值。</param>
        /// <param name="y">拟合直线上一点的 Y 坐标，须为有限值。</param>
        /// <param name="distanceThreshold">原生拟合实际接收的正有限距离阈值，单位与 points 一致。</param>
        /// <returns>包含直线及两类候选点的本帧快照；直线无效时返回失败结果，非有限点不参与显示。</returns>
        /// <remarks>原生接口不返回 RANSAC 中间内点索引，因此按最终直线的垂距分类；发布后内部点数组只读使用。</remarks>
        private static BaseLineResult CreateBaseLineFitResult(Mat points, double vx, double vy, double x, double y,
            double distanceThreshold)
        {
            BaseLineResult line = BaseLineResult.Create(vx, vy, x, y);
            if (!line.IsValid) return line;
            var inliers = new List<OpenCvSharp.Point2d>();
            var rejected = new List<OpenCvSharp.Point2d>();
            for (int index = 0; index < points.Rows; index++)
            {
                double px = points.At<double>(index, 0), py = points.At<double>(index, 1);
                if (!SizeCorrectionMatrix.IsFinite(px) || !SizeCorrectionMatrix.IsFinite(py)) continue;
                // 单位方向向量的叉积绝对值即垂距；必须在尺寸矫正前判断，避免拉伸或剪切改变点的归属。
                double distance = Math.Abs((px - line.X) * line.Vy - (py - line.Y) * line.Vx);
                var point = new OpenCvSharp.Point2d(px, py);
                if (distance <= distanceThreshold) inliers.Add(point);
                else rejected.Add(point);
            }
            line.InlierPoints = inliers.ToArray();
            line.RejectedPoints = rejected.ToArray();
            return line;
        }

        /// <summary>复制框几何和显示属性，避免跨图片共享可变对象。</summary>
        public static RectData CloneBaseLineRegion(RectData region)
        {
            if (region == null) return null;
            return new RectData
            {
                Id = region.Id, X = region.X, Y = region.Y,
                Width = region.Width, Height = region.Height, Angle = region.Angle,
                IsDraggable = region.IsDraggable, IsRotatable = region.IsRotatable,
                StrokeColor = region.StrokeColor, StrokeThickness = region.StrokeThickness
            };
        }

        /// <summary>验证基准框可用于原图取点或旧轮廓坐标取点。</summary>
        /// <param name="region">待验证的基准框，空引用视为无效。</param>
        /// <exception cref="InvalidOperationException">框为空，任一几何量非有限值或尺寸非正。</exception>
        private static void ValidateBaseLineRegion(RectData region)
        {
            if (!IsValidBaseLineRegion(region))
                throw new InvalidOperationException("基准线检测框无效。");
        }

        /// <summary>判断基准框是否具有可计算的中心、角度和尺寸，便于裁剪阶段安全处理无效配置。</summary>
        /// <param name="region">待检查的基准框，允许为空。</param>
        /// <returns>框存在、几何量有限且宽高为正时返回 true。</returns>
        private static bool IsValidBaseLineRegion(RectData region)
        {
            return region != null && SizeCorrectionMatrix.IsFinite(region.CenterX)
                && SizeCorrectionMatrix.IsFinite(region.CenterY) && SizeCorrectionMatrix.IsFinite(region.Angle)
                && SizeCorrectionMatrix.IsFinite(region.Width) && SizeCorrectionMatrix.IsFinite(region.Height)
                && region.Width > 0 && region.Height > 0;
        }

        /// <summary>计算当前检测轮廓用的原图裁剪框，并检查整数像素范围。</summary>
        /// <param name="image">当前帧完整原图，只读取宽高。</param>
        /// <param name="frame">当前配方中的归一化裁剪坐标，未启用裁剪时使用整张原图。</param>
        /// <returns>原图内的像素矩形，右边界和下边界不包含在内。</returns>
        /// <exception cref="InvalidOperationException">裁剪框为空或超出原图。</exception>
        private static OpenCvSharp.Rect GetDetectionCrop(Mat image, ImageSet frame)
        {
            int left = frame.启用裁剪 ? (int)(frame.LeftX * image.Cols) : 0;
            int top = frame.启用裁剪 ? (int)(frame.TopY * image.Rows) : 0;
            int width = frame.启用裁剪 ? (int)((frame.RightX - frame.LeftX) * image.Cols) : image.Cols;
            int height = frame.启用裁剪 ? (int)((frame.DownY - frame.TopY) * image.Rows) : image.Rows;
            if (left < 0 || top < 0 || width <= 0 || height <= 0 || width > image.Cols - left || height > image.Rows - top)
                throw new InvalidOperationException("裁剪范围无效。");
            return new OpenCvSharp.Rect(left, top, width, height);
        }

        /// <summary>计算红框和两个旋转绿框在原图内的最小轴对齐包围框，一次裁图即可覆盖三处取点范围。</summary>
        /// <param name="image">当前帧原图，只用于将包围框限制在实际像素边界内。</param>
        /// <param name="frame">本帧原图基准框。无效框由拟合阶段给出错误，包围框计算时跳过。</param>
        /// <param name="crop">原图内有效的红框，作为包围框的初始范围。</param>
        /// <returns>原图内向外取整的包围框；红框已包含绿框时返回红框。</returns>
        private static OpenCvSharp.Rect GetBaseLineExtractionCrop(Mat image, ImageSet frame, OpenCvSharp.Rect crop)
        {
            int left = crop.X, top = crop.Y, right = crop.Right, bottom = crop.Bottom;
            foreach (RectData region in new[] { frame.baseLineRegion1, frame.baseLineRegion2 })
            {
                if (!IsValidBaseLineRegion(region)) continue;
                double angle = region.Angle * (Math.PI / 180);
                double halfX = Math.Abs(Math.Cos(angle)) * (region.Width / 2) + Math.Abs(Math.Sin(angle)) * (region.Height / 2);
                double halfY = Math.Abs(Math.Sin(angle)) * (region.Width / 2) + Math.Abs(Math.Cos(angle)) * (region.Height / 2);
                double minX = region.CenterX - halfX, maxX = region.CenterX + halfX;
                double minY = region.CenterY - halfY, maxY = region.CenterY + halfY;
                if (maxX < 0 || maxY < 0 || minX >= image.Cols || minY >= image.Rows) continue;
                left = Math.Min(left, (int)Math.Max(0, Math.Floor(minX)));
                top = Math.Min(top, (int)Math.Max(0, Math.Floor(minY)));
                // 右下边界为开区间，框边在整数像素上时也要保留这一像素。
                right = Math.Max(right, (int)Math.Min(image.Cols, Math.Floor(maxX) + 1));
                bottom = Math.Max(bottom, (int)Math.Min(image.Rows, Math.Floor(maxY) + 1));
            }
            return new OpenCvSharp.Rect(left, top, right - left, bottom - top);
        }

        /// <summary>对指定原图窗口执行一次激光提取，统一将输出补偿到标定使用的像素坐标。</summary>
        /// <param name="image">只读借用的原图，调用期间保持有效。</param>
        /// <param name="camera">含标定所需的相机像素偏移。</param>
        /// <param name="frame">提供激光灰度阈值和最小线宽。</param>
        /// <param name="crop">原图内已验证的像素窗口。</param>
        /// <returns>两列激光像素；调用者拥有并负责释放输出 Mat。</returns>
        /// <remarks>不复制原图；裁剪视图和提取异常时的输出由本方法释放。</remarks>
        private static Mat ExtractLaserInCrop(Mat image, CamParam camera, ImageSet frame, OpenCvSharp.Rect crop)
        {
            using (var view = new Mat(image, crop))
            {
                Mat pixels = null;
                try
                {
                    getLaserPosition(view, frame.minThreshold, frame.laserMinWidth, out pixels,
                        camera.OffsetX + crop.X, camera.OffsetY + crop.Y);
                    return pixels;
                }
                catch
                {
                    pixels?.Dispose();
                    throw;
                }
            }
        }

        /// <summary>对检测裁剪框与所需原图基准框的包围区域提取一次激光，再按原红框筛出涂胶轮廓。</summary>
        /// <param name="image">当前帧完整原图，调用期间只读借用。</param>
        /// <param name="camera">用于将原图坐标补偿到标定像素坐标。</param>
        /// <param name="frame">本帧裁剪、基准框和激光提取参数。</param>
        /// <param name="includeBaseLine">是否需要原图基准线取点；只有基准线来源相机或单路启用基准线时传 true。</param>
        /// <param name="expandedPixels">包围框比红框大时输出完整提取点，供基准线筛选使用；否则为空并复用返回的轮廓。</param>
        /// <returns>原检测裁剪范围内的轮廓，坐标含相机偏移；没有检测点时返回空 Mat。</returns>
        /// <remarks>调用方分别释放返回值和 expandedPixels，两者不会指向同一个 Mat。支持对不同相机的只读输入并行执行。</remarks>
        internal static Mat ExtractDetectionPixels(Mat image, CamParam camera, ImageSet frame, bool includeBaseLine, out Mat expandedPixels)
        {
            expandedPixels = null;
            var crop = GetDetectionCrop(image, frame);
            var bounds = includeBaseLine && frame.baseLineInImageCoordinates && frame.启用裁剪
                ? GetBaseLineExtractionCrop(image, frame, crop) : crop;
            Mat pixels = ExtractLaserInCrop(image, camera, frame, bounds);
            if (bounds == crop) return pixels;
            try
            {
                var outline = new List<OpenCvSharp.Point2d>(pixels.Rows);
                for (int i = 0; i < pixels.Rows; i++)
                {
                    double x = pixels.At<double>(i, 0), y = pixels.At<double>(i, 1);
                    double rawX = x - camera.OffsetX, rawY = y - camera.OffsetY;
                    if (rawX >= crop.X && rawX < crop.Right && rawY >= crop.Y && rawY < crop.Bottom)
                        outline.Add(new OpenCvSharp.Point2d(x, y));
                }
                Mat result = CreateLaserPointMat(outline);
                expandedPixels = pixels;
                return result;
            }
            catch
            {
                pixels.Dispose();
                throw;
            }
        }

        /// <summary>构造两列双精度激光点矩阵，供标定和原生拟合使用。</summary>
        /// <param name="points">有序点集合，允许为空集合；坐标含原相机像素偏移。</param>
        /// <returns>由调用方释放的独立点阵。</returns>
        private static Mat CreateLaserPointMat(List<OpenCvSharp.Point2d> points)
        {
            var result = new Mat(points.Count, 2, MatType.CV_64FC1);
            for (int i = 0; i < points.Count; i++)
            {
                result.At<double>(i, 0) = points[i].X;
                result.At<double>(i, 1) = points[i].Y;
            }
            return result;
        }

        /// <summary>从已提取的像素点中筛选两个原图绿框内的候选点，重叠框的同一个样本只返回一次。</summary>
        /// <param name="image">只读取宽高的原图，用于校验框的示教尺寸。</param>
        /// <param name="camera">含两个轴的像素偏移，筛选时转回不含偏移的原图坐标。</param>
        /// <param name="frame">包含两个原图基准框和记录的示教尺寸。</param>
        /// <param name="pixels">已覆盖基准框的两列激光点，含相机偏移，借用且不修改。</param>
        /// <returns>两个框的候选点，保留相机偏移，调用方负责释放。</returns>
        /// <exception cref="InvalidOperationException">原图尺寸改变、框或点格式无效，或任意框中有效点不足。</exception>
        private static Mat SelectImageBaseLinePoints(Mat image, CamParam camera, ImageSet frame, Mat pixels)
        {
            if ((frame.baseLineImageWidth > 0 && frame.baseLineImageWidth != image.Cols)
                || (frame.baseLineImageHeight > 0 && frame.baseLineImageHeight != image.Rows))
                throw new InvalidOperationException("原图尺寸已改变，请重新设置基准线框。");
            if (!pixels.Empty() && (pixels.Cols != 2 || pixels.Type() != MatType.CV_64FC1))
                throw new InvalidOperationException("激光点坐标格式无效。");
            var points = new List<OpenCvSharp.Point2d>();
            var seen = new HashSet<int>();
            foreach (RectData region in new[] { frame.baseLineRegion1, frame.baseLineRegion2 })
            {
                ValidateBaseLineRegion(region);
                double angle = region.Angle * (Math.PI / 180), cos = Math.Cos(angle), sin = Math.Sin(angle);
                int selectedCount = 0;
                for (int i = 0; i < pixels.Rows; i++)
                {
                    double x = pixels.At<double>(i, 0), y = pixels.At<double>(i, 1);
                    if (!SizeCorrectionMatrix.IsFinite(x) || !SizeCorrectionMatrix.IsFinite(y)) continue;
                    double dx = x - camera.OffsetX - region.CenterX, dy = y - camera.OffsetY - region.CenterY;
                    if (Math.Abs(dx * cos + dy * sin) > region.Width / 2
                        || Math.Abs(-dx * sin + dy * cos) > region.Height / 2) continue;
                    selectedCount++;
                    if (seen.Add(i)) points.Add(new OpenCvSharp.Point2d(x, y));
                }
                if (selectedCount < 2) throw new InvalidOperationException("基准线检测框内没有足够的有效激光点。");
            }
            return CreateLaserPointMat(points);
        }

        /// <summary>提取原图基准框内的激光点。红框覆盖绿框时复用已有点，否则从三框的包围区域取点。</summary>
        /// <param name="image">当前帧完整原图，只读借用。</param>
        /// <param name="camera">提供原图与标定像素坐标之间的偏移。</param>
        /// <param name="frame">提供红框裁剪、两个绿框几何和激光提取参数。</param>
        /// <param name="extractedPixels">已提取的红框轮廓，可为空。借用的点始终含相机像素偏移。</param>
        /// <returns>带相机偏移的基准候选点，由调用方释放。</returns>
        /// <exception cref="InvalidOperationException">原图、裁剪框或基准框无效，或基准框内激光点不足。</exception>
        public static Mat ExtractImageBaseLinePoints(Mat image, CamParam camera, ImageSet frame, Mat extractedPixels = null)
        {
            if (image == null || image.Empty()) throw new InvalidOperationException("基准线原图为空。");
            var crop = GetDetectionCrop(image, frame);
            var bounds = frame.启用裁剪 ? GetBaseLineExtractionCrop(image, frame, crop) : crop;
            if (extractedPixels != null && bounds == crop)
                return SelectImageBaseLinePoints(image, camera, frame, extractedPixels);
            using (Mat pixels = ExtractLaserInCrop(image, camera, frame, bounds))
                return SelectImageBaseLinePoints(image, camera, frame, pixels);
        }

        /// <summary>直接在原图基准框内取激光像素点，以像素垂距拟合基准线，再将直线和分类点转换到检测轮廓坐标。</summary>
        /// <param name="image">本帧完整原图，须非空；不修改或释放。</param>
        /// <param name="camera">相机配置，提供像素偏移，不允许为空。</param>
        /// <param name="calibration">像素到物理平面的标定参数，不允许为空。</param>
        /// <param name="lightPose">光平面位姿，用于物理坐标转换和轮廓缩放。</param>
        /// <param name="frame">本帧配置，提供基准框、坐标模式和尺寸矩阵，调用期间不得修改。</param>
        /// <param name="cut">本段配置；scaleSize 为每毫米的轮廓坐标单位，须大于零。</param>
        /// <param name="angleScale">X 方向角度补偿比例，默认为 1，须为大于 1e-6 的有限值。</param>
        /// <param name="applySizeCorrection">默认为 true，使直线及分类点与已矫正轮廓一致；尺寸试算传 false 并随后应用候选矩阵。</param>
        /// <param name="extractedPixels">可复用的激光像素点，须包含相机偏移；为空时重新提取，不由本方法释放。</param>
        /// <param name="lightCoordinates">为 true 时直接返回米制光平面坐标，供多相机刚体变换使用，并忽略轮廓尺寸矫正。</param>
        /// <returns>未启用原图基准框时为空；成功返回本帧直线及分类点快照，提取或拟合异常转换为带原因的失败结果。</returns>
        /// <remarks>原图拟合采用固定 1 像素阈值，分类在透视转换前完成；框几何始终使用原图坐标。只释放内部创建的 Mat，不修改车型参数。</remarks>
        public static BaseLineResult PrepareImageBaseLine(Mat image, CamParam camera, CameraParameters calibration,
            PoseParameters lightPose, ImageSet frame, CutSet cut, double angleScale = 1, bool applySizeCorrection = true,
            Mat extractedPixels = null, bool lightCoordinates = false)
        {
            return PrepareDetectionBaseLine(image, camera, calibration, lightPose, frame, cut,
                extractedPixels, null, angleScale, applySizeCorrection, lightCoordinates);
        }

        /// <summary>复用一次提取出的激光点，在绿框内拟合基准线并将拟合点、剔除点转换到输出坐标。</summary>
        /// <param name="image">只读借用的完整原图，校验基准框示教尺寸。</param>
        /// <param name="camera">当前相机配置，提供像素偏移。</param>
        /// <param name="calibration">像素到光平面的标定参数。</param>
        /// <param name="lightPose">标定使用的光平面位姿。</param>
        /// <param name="frame">逐帧基准框和尺寸校正配置，只读借用。</param>
        /// <param name="cut">检测段坐标放大倍数和显示范围。</param>
        /// <param name="extractedPixels">红框内的轮廓点，含相机偏移；直接调用时允许为空。</param>
        /// <param name="expandedPixels">联合裁剪框的完整点集，超出红框时由提取方法提供，否则为空。两个点集均由调用方释放。</param>
        /// <param name="angleScale">检测轮廓 X 轴角度补偿比例，默认 1，须为有限正数。</param>
        /// <param name="applySizeCorrection">是否应用尺寸校正，默认 true；米制光平面输出时忽略。</param>
        /// <param name="lightCoordinates">是否输出米制光平面坐标，融合投影时为 true。</param>
        /// <returns>含分类点的拟合结果或失败原因；没有启用原图基准线时为空。</returns>
        internal static BaseLineResult PrepareDetectionBaseLine(Mat image, CamParam camera, CameraParameters calibration,
            PoseParameters lightPose, ImageSet frame, CutSet cut, Mat extractedPixels, Mat expandedPixels,
            double angleScale = 1, bool applySizeCorrection = true, bool lightCoordinates = false)
        {
            if (!frame.isUseBaseLine || !frame.baseLineInImageCoordinates) return null;
            try
            {
                if (cut.scaleSize <= 0 || !SizeCorrectionMatrix.IsFinite(angleScale) || angleScale <= 1e-6)
                    throw new InvalidOperationException("基准线坐标转换比例无效。");
                using (Mat pixels = expandedPixels == null ? ExtractImageBaseLinePoints(image, camera, frame, extractedPixels)
                    : SelectImageBaseLinePoints(image, camera, frame, expandedPixels))
                {
                    // 原图像素垂距独立于物理坐标缩放；该阈值用于排除亮带内明显跳行的候选点。
                    const float distanceThresholdPixels = 1.0f;
                    int status = ransacFitLineFast(pixels.CvPtr, out double vx, out double vy,
                        out double x, out double y, distanceThresholdPixels);
                    if (status != 0) return BaseLineResult.Failure("原图基准点拟合失败（状态 " + status + "）。");

                    BaseLineResult pixelLine = CreateBaseLineFitResult(pixels, vx, vy, x, y, distanceThresholdPixels);
                    BaseLineResult line = ProjectImageBaseLine(pixelLine, calibration, lightPose, cut, angleScale, lightCoordinates);
                    return applySizeCorrection && !lightCoordinates ? TransformBaseLine(line, frame.GetSizeCorrectionMatrix()) : line;
                }
            }
            catch (Exception ex) { return BaseLineResult.Failure(ex.Message); }
        }

        /// <summary>映射像素拟合线的两个采样点并重建物理基准线，同时把分类点投影到同一轮廓坐标供显示。</summary>
        /// <param name="pixelLine">使用含相机偏移的像素坐标拟合的结果，内点须覆盖至少两个不同的沿线位置；输入结果按只读使用。</param>
        /// <param name="calibration">当前相机的像素到光平面标定参数，不允许为空。</param>
        /// <param name="lightPose">光平面相对相机的位姿，用于射线求交和轮廓 Y 方向缩放。</param>
        /// <param name="cut">当前检测段配置，提供正的每毫米坐标倍数和画布尺寸。</param>
        /// <param name="angleScale">已校验为大于 1e-6 的有限 X 方向角度补偿比例。</param>
        /// <param name="lightCoordinates">为 true 时保留米制光平面坐标，无需应用二维画布比例。</param>
        /// <returns>指定坐标系中的基准线和保留分类的内点、剔除点。源线、跨度或投影无效时返回失败结果。</returns>
        /// <remarks>所有临时 Mat 均在方法内释放；调用期间不得修改输入参数。标定或原生计算异常由上层转换为当前帧失败。</remarks>
        private static BaseLineResult ProjectImageBaseLine(BaseLineResult pixelLine, CameraParameters calibration,
            PoseParameters lightPose, CutSet cut, double angleScale, bool lightCoordinates)
        {
            if (!pixelLine.IsValid) return pixelLine;
            if (pixelLine.InlierPoints.Length < 2) return BaseLineResult.Failure("原图基准线的有效拟合点不足。");

            // 在内点覆盖的范围内选取拟合线上的两端，避免用相距过近的点求方向或向框外外推。
            double first = double.PositiveInfinity, last = double.NegativeInfinity;
            foreach (OpenCvSharp.Point2d point in pixelLine.InlierPoints)
            {
                double along = (point.X - pixelLine.X) * pixelLine.Vx + (point.Y - pixelLine.Y) * pixelLine.Vy;
                first = Math.Min(first, along);
                last = Math.Max(last, along);
            }
            if (last - first < 1e-9) return BaseLineResult.Failure("原图基准线的拟合点跨度不足。");

            OpenCvSharp.Point2d[][] groups = { pixelLine.InlierPoints, pixelLine.RejectedPoints };
            using (Mat pixels = new Mat(2 + groups[0].Length + groups[1].Length, 2, MatType.CV_64FC1))
            {
                pixels.At<double>(0, 0) = pixelLine.X + first * pixelLine.Vx;
                pixels.At<double>(0, 1) = pixelLine.Y + first * pixelLine.Vy;
                pixels.At<double>(1, 0) = pixelLine.X + last * pixelLine.Vx;
                pixels.At<double>(1, 1) = pixelLine.Y + last * pixelLine.Vy;
                int row = 2;
                foreach (OpenCvSharp.Point2d[] group in groups)
                    foreach (OpenCvSharp.Point2d point in group)
                    {
                        pixels.At<double>(row, 0) = point.X;
                        pixels.At<double>(row, 1) = point.Y;
                        row++;
                    }

                // 标定为透视映射，不能把像素方向向量当作位置直接变换。线端点和显示点共用一次标定。
                GetXY(calibration, lightPose, pixels, out Mat physical);
                using (physical)
                {
                    if (physical.Rows != pixels.Rows || physical.Cols != 2 || physical.Type() != MatType.CV_64FC1)
                        return BaseLineResult.Failure("原图基准点转换到光平面失败。");
                    if (lightCoordinates)
                    {
                        double x = physical.At<double>(0, 0), y = physical.At<double>(0, 1);
                        BaseLineResult line = BaseLineResult.Create(physical.At<double>(1, 0) - x, physical.At<double>(1, 1) - y, x, y);
                        if (!line.IsValid) return line;
                        row = 2;
                        line.InlierPoints = ReadProjectedBaseLinePoints(physical, ref row, groups[0].Length, 1);
                        line.RejectedPoints = ReadProjectedBaseLinePoints(physical, ref row, groups[1].Length, 1);
                        return line;
                    }
                    scalePoint(physical, cut, 90 - lightPose.rx, out Mat scaled);
                    using (scaled)
                    {
                        double x = scaled.At<double>(0, 0) * angleScale, y = scaled.At<double>(0, 1);
                        BaseLineResult line = BaseLineResult.Create(scaled.At<double>(1, 0) * angleScale - x,
                            scaled.At<double>(1, 1) - y, x, y);
                        if (!line.IsValid) return line;

                        row = 2;
                        line.InlierPoints = ReadProjectedBaseLinePoints(scaled, ref row, groups[0].Length, angleScale);
                        line.RejectedPoints = ReadProjectedBaseLinePoints(scaled, ref row, groups[1].Length, angleScale);
                        return line;
                    }
                }
            }
        }

        /// <summary>
        /// 复用单路基准线查找，返回可进行刚体变换的米制光平面直线。旧基准框仍在原轮廓坐标取点，
        /// 拟合后逆转尺寸矩阵、角度补偿和画布偏移。回退到主相机时同样只拟合一次。
        /// </summary>
        /// <param name="image">当前相机的完整原图，借用且不修改。</param>
        /// <param name="camera">当前相机的图像偏移和采集配置。</param>
        /// <param name="calibration">像素射线和光平面标定参数。</param>
        /// <param name="lightPose">光平面在相机中的位姿。</param>
        /// <param name="frame">基准线相机同一参数位置的配置；本方法不修改配方的启用状态。</param>
        /// <param name="cut">当前段的轮廓画布大小及每毫米坐标倍数。</param>
        /// <param name="pixels">红框内的像素轮廓，包含相机和裁剪偏移，可用于原图或旧轮廓框。</param>
        /// <param name="expandedPixels">绿框超出红框时的一次联合提取结果，可为空，调用方持有。</param>
        /// <param name="angleScale">旧轮廓坐标的 X 向角度补偿比例，必须大于零。</param>
        /// <returns>米制光平面直线及原有分类的拟合点和剔除点，或保留具体原因的失败结果。输出不持有 Mat。</returns>
        internal static BaseLineResult PrepareSectionBaseLine(Mat image, CamParam camera, CameraParameters calibration,
            PoseParameters lightPose, ImageSet frame, CutSet cut, Mat pixels, Mat expandedPixels, double angleScale)
        {
            if (frame.baseLineInImageCoordinates)
            {
                ImageSet source = frame.Clone();
                source.isUseBaseLine = true;
                return PrepareDetectionBaseLine(image, camera, calibration, lightPose, source, cut,
                    pixels, expandedPixels, lightCoordinates: true);
            }
            ValidateBaseLineRegion(frame.baseLineRegion1);
            ValidateBaseLineRegion(frame.baseLineRegion2);
            double scale = 1000.0 * cut.scaleSize;
            double heightScale = scale * Math.Cos((90 - lightPose.rx) * Math.PI / 180);
            if (scale <= 0 || Math.Abs(heightScale) < 1e-9 || angleScale < 1e-6)
                return BaseLineResult.Failure("旧基准线框的光平面比例无效，请重新示教原图基准框。");

            GetXY(calibration, lightPose, pixels, out Mat light);
            using (light)
            {
                scalePoint(light, cut, 90 - lightPose.rx, out Mat contour);
                using (contour)
                using (var first = new Mat())
                using (var second = new Mat())
                using (var selected = new Mat())
                {
                    for (int i = 0; i < contour.Rows; i++) contour.At<double>(i, 0) *= angleScale;
                    ApplySizeCorrection(contour, frame);
                    RectData a = frame.baseLineRegion1, b = frame.baseLineRegion2;
                    GetPointsInRotatedRect(contour.CvPtr, first.CvPtr, a.CenterX, a.CenterY, a.Width, a.Height, a.Angle);
                    GetPointsInRotatedRect(contour.CvPtr, second.CvPtr, b.CenterX, b.CenterY, b.Width, b.Height, b.Angle);
                    if (first.Rows < 2 || second.Rows < 2)
                        return BaseLineResult.Failure("旧基准线检测框内有效激光点不足。");
                    Cv2.VConcat(first, second, selected);
                    if (FitBaseLineBeforeSizeCorrection(selected, frame, 0.5 * cut.scaleSize, out BaseLineResult line) != 0)
                        return line;
                    line = TransformBaseLine(line, frame.GetSizeCorrectionMatrix().Inverse());
                    BaseLineResult lightLine = BaseLineResult.Create(line.Vx / (angleScale * scale), line.Vy / heightScale,
                        (line.X / angleScale - cut.ShowWidth * cut.scaleSize / 2) / scale,
                        (line.Y - cut.ShowHeight * cut.scaleSize / 2) / heightScale);
                    if (!lightLine.IsValid) return lightLine;

                    /// <summary>将去掉尺寸矫正的旧轮廓点按基准线同样的比例和偏移还原到光平面。</summary>
                    /// <param name="point">旧轮廓坐标中的已分类激光点。</param>
                    /// <returns>米制光平面坐标，用于之后的刚体变换。</returns>
                    OpenCvSharp.Point2d ToLight(OpenCvSharp.Point2d point) => new OpenCvSharp.Point2d(
                        (point.X / angleScale - cut.ShowWidth * cut.scaleSize / 2) / scale,
                        (point.Y - cut.ShowHeight * cut.scaleSize / 2) / heightScale);
                    lightLine.InlierPoints = line.InlierPoints.Select(ToLight).ToArray();
                    lightLine.RejectedPoints = line.RejectedPoints.Select(ToLight).ToArray();
                    return lightLine;
                }
            }
        }

        /// <summary>从批量投影结果复制一类显示点，保留像素拟合时的分类并应用轮廓 X 方向角度补偿。</summary>
        /// <param name="scaled">尺寸矫正前的两列双精度轮廓点，输入 Mat 由调用方释放。</param>
        /// <param name="row">该类的起始行，返回时推进到下一类的起始行。</param>
        /// <param name="count">该类的原始点数，须非负且不超过起始行后的剩余行数。</param>
        /// <param name="angleScale">已校验的有限正 X 方向角度补偿比例。</param>
        /// <returns>本帧独立的显示点数组，省略不能绘制的非有限坐标；没有有效点时为空数组。</returns>
        private static OpenCvSharp.Point2d[] ReadProjectedBaseLinePoints(Mat scaled, ref int row, int count, double angleScale)
        {
            if (count == 0) return Array.Empty<OpenCvSharp.Point2d>();
            var points = new OpenCvSharp.Point2d[count];
            int validCount = 0;
            int endRow = row + count;
            for (; row < endRow; row++)
            {
                double x = scaled.At<double>(row, 0) * angleScale, y = scaled.At<double>(row, 1);
                if (SizeCorrectionMatrix.IsFinite(x) && SizeCorrectionMatrix.IsFinite(y))
                    points[validCount++] = new OpenCvSharp.Point2d(x, y);
            }
            if (validCount != count) Array.Resize(ref points, validCount);
            return points;
        }

        /// <summary>将本帧基准线及分类点同步进行仿射尺寸矫正，不重新拟合或重新分类。</summary>
        /// <param name="line">待变换的基准线及只读点快照；为空或无效时原样返回。</param>
        /// <param name="matrix">有效尺寸矩阵，方向只应用线性部分，点坐标同时应用平移。</param>
        /// <returns>独立的变换结果及点数组；不改变输入快照，变换后方向无效时返回失败结果。</returns>
        /// <remarks>不持有非托管资源；调用期间输入数组不得被修改，矩阵校验异常向调用方传播。</remarks>
        public static BaseLineResult TransformBaseLine(BaseLineResult line, SizeCorrectionMatrix matrix)
        {
            if (line == null || !line.IsValid) return line;
            matrix.Validate();
            // 方向只应用线性部分，线上一点同时应用平移。
            matrix.Transform(line.X, line.Y, out double x, out double y);
            BaseLineResult transformed = BaseLineResult.Create(matrix.M00 * line.Vx + matrix.M01 * line.Vy,
                matrix.M10 * line.Vx + matrix.M11 * line.Vy, x, y);
            if (transformed.IsValid)
            {
                transformed.InlierPoints = TransformBaseLinePoints(line.InlierPoints, matrix);
                transformed.RejectedPoints = TransformBaseLinePoints(line.RejectedPoints, matrix);
            }
            return transformed;
        }

        /// <summary>复制并变换一类基准候选点，保持索引及内外点归属不变。</summary>
        /// <param name="points">与基准线同坐标的只读点数组，不允许为空；空数组表示该类无点。</param>
        /// <param name="matrix">已由调用方校验的尺寸矩阵，应用线性变换和平移。</param>
        /// <returns>变换后的独立数组；空输入返回共享的空数组，无需释放资源。</returns>
        /// <remarks>不修改输入；点数组仅用于本帧显示，变换后由结果对象托管。</remarks>
        private static OpenCvSharp.Point2d[] TransformBaseLinePoints(OpenCvSharp.Point2d[] points, SizeCorrectionMatrix matrix)
        {
            if (points.Length == 0) return Array.Empty<OpenCvSharp.Point2d>();
            var transformed = new OpenCvSharp.Point2d[points.Length];
            for (int index = 0; index < points.Length; index++)
            {
                matrix.Transform(points[index].X, points[index].Y, out double x, out double y);
                transformed[index] = new OpenCvSharp.Point2d(x, y);
            }
            return transformed;
        }

        /// <summary>
        /// 旧轮廓框通过标定映射的反向采样迁移到原图，避免假定像素到物理平面为仿射变换。
        /// 不写磁盘；两个框均转换成功后才由调用方提交。采样外接矩形需要调试人员复核。
        /// </summary>
        public static RectData[] ConvertLegacyBaseLineRegions(Mat image, CamParam camera, CameraParameters calibration,
            PoseParameters lightPose, ImageSet frame, CutSet cut, double angleScale)
        {
            if (image == null || image.Empty() || cut.scaleSize <= 0 || !SizeCorrectionMatrix.IsFinite(angleScale) || angleScale <= 1e-6)
                throw new InvalidOperationException("没有有效的原图或基准线转换参数。");
            List<OpenCvSharp.Point2f>[] support = GetLegacyBaseLineSupport(image, camera, calibration, lightPose, frame, cut, angleScale);
            const int step = 2;
            int columns = (image.Cols + step - 1) / step, rows = (image.Rows + step - 1) / step;
            using (Mat pixels = new Mat(columns * rows, 2, MatType.CV_64FC1))
            {
                for (int row = 0; row < rows; row++)
                    for (int col = 0; col < columns; col++)
                    {
                        int index = row * columns + col;
                        pixels.At<double>(index, 0) = col * step + camera.OffsetX;
                        pixels.At<double>(index, 1) = row * step + camera.OffsetY;
                    }
                GetXY(calibration, lightPose, pixels, out Mat physical);
                using (physical)
                {
                    scalePoint(physical, cut, 90 - lightPose.rx, out Mat contour);
                    using (contour)
                    {
                        for (int i = 0; i < contour.Rows; i++) contour.At<double>(i, 0) *= angleScale;
                        ApplySizeCorrection(contour, frame);
                        var converted = new List<RectData>();
                        foreach (RectData region in new[] { frame.baseLineRegion1, frame.baseLineRegion2 })
                        {
                            ValidateBaseLineRegion(region);
                            double angle = region.Angle * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
                            var selected = new List<OpenCvSharp.Point2f>();
                            for (int i = 0; i < contour.Rows; i++)
                            {
                                double dx = contour.At<double>(i, 0) - region.CenterX, dy = contour.At<double>(i, 1) - region.CenterY;
                                if (Math.Abs(dx * cos + dy * sin) <= region.Width / 2
                                    && Math.Abs(-dx * sin + dy * cos) <= region.Height / 2)
                                    selected.Add(new OpenCvSharp.Point2f((float)(pixels.At<double>(i, 0) - camera.OffsetX),
                                        (float)(pixels.At<double>(i, 1) - camera.OffsetY)));
                            }
                            if (selected.Count < 3) throw new InvalidOperationException("旧基准框无法映射到当前原图，请检查标定、图像和角度补偿参数。");
                            RotatedRect bounds = Cv2.MinAreaRect(selected);
                            RectData mapped = CloneBaseLineRegion(region);
                            mapped.Width = Math.Max(4, bounds.Size.Width + 2 * step);
                            mapped.Height = Math.Max(4, bounds.Size.Height + 2 * step);
                            mapped.X = bounds.Center.X - mapped.Width / 2;
                            mapped.Y = bounds.Center.Y - mapped.Height / 2;
                            mapped.Angle = bounds.Angle;
                            // 反投影外接框会扩大切向选点范围；用旧框实际选中的激光点恢复取点跨度。
                            List<OpenCvSharp.Point2f> laserPoints = support[converted.Count];
                            if (laserPoints.Count >= 2)
                            {
                                double a = mapped.Angle * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
                                double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
                                double minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
                                foreach (OpenCvSharp.Point2f point in laserPoints)
                                {
                                    double dx = point.X - bounds.Center.X, dy = point.Y - bounds.Center.Y;
                                    double u = dx * c + dy * s, v = -dx * s + dy * c;
                                    minU = Math.Min(minU, u); maxU = Math.Max(maxU, u);
                                    minV = Math.Min(minV, v); maxV = Math.Max(maxV, v);
                                }
                                double cx = bounds.Center.X, cy = bounds.Center.Y;
                                if (maxU - minU >= maxV - minV)
                                {
                                    mapped.Width = Math.Max(2, maxU - minU + 0.5);
                                    double mid = (minU + maxU) / 2; cx += mid * c; cy += mid * s;
                                }
                                else
                                {
                                    mapped.Height = Math.Max(2, maxV - minV + 0.5);
                                    double mid = (minV + maxV) / 2; cx -= mid * s; cy += mid * c;
                                }
                                mapped.X = cx - mapped.Width / 2;
                                mapped.Y = cy - mapped.Height / 2;
                            }
                            converted.Add(mapped);
                        }
                        return converted.ToArray();
                    }
                }
            }
        }

        private static List<OpenCvSharp.Point2f>[] GetLegacyBaseLineSupport(Mat image, CamParam camera,
            CameraParameters calibration, PoseParameters lightPose, ImageSet frame, CutSet cut, double angleScale)
        {
            var support = new[] { new List<OpenCvSharp.Point2f>(), new List<OpenCvSharp.Point2f>() };
            int left = frame.启用裁剪 ? (int)(frame.LeftX * image.Cols) : 0;
            int top = frame.启用裁剪 ? (int)(frame.TopY * image.Rows) : 0;
            int width = frame.启用裁剪 ? (int)((frame.RightX - frame.LeftX) * image.Cols) : image.Cols;
            int height = frame.启用裁剪 ? (int)((frame.DownY - frame.TopY) * image.Rows) : image.Rows;
            using (Mat crop = new Mat(image, new OpenCvSharp.Rect(left, top, width, height)))
            {
                getLaserPosition(crop, frame.minThreshold, frame.laserMinWidth, out Mat pixels, camera.OffsetX + left, camera.OffsetY + top);
                using (pixels)
                {
                    if (pixels.Empty()) return support;
                    GetXY(calibration, lightPose, pixels, out Mat physical);
                    using (physical)
                    {
                        scalePoint(physical, cut, 90 - lightPose.rx, out Mat contour);
                        using (contour)
                        {
                            for (int i = 0; i < contour.Rows; i++) contour.At<double>(i, 0) *= angleScale;
                            ApplySizeCorrection(contour, frame);
                            Mat filtered;
                            if (frame.离散去噪)
                                TrajectoryDiscreteFilter(contour, out filtered, frame.分段距离 * cut.scaleSize, frame.成段点数);
                            else filtered = contour.Clone();
                            using (filtered)
                            {
                                var kept = new HashSet<Tuple<double, double>>();
                                for (int i = 0; i < filtered.Rows; i++) kept.Add(Tuple.Create(filtered.At<double>(i, 0), filtered.At<double>(i, 1)));
                                RectData[] regions = { frame.baseLineRegion1, frame.baseLineRegion2 };
                                for (int r = 0; r < regions.Length; r++)
                                {
                                    RectData region = regions[r]; ValidateBaseLineRegion(region);
                                    double a = region.Angle * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
                                    for (int i = 0; i < contour.Rows; i++)
                                    {
                                        double x = contour.At<double>(i, 0), y = contour.At<double>(i, 1);
                                        if (!kept.Contains(Tuple.Create(x, y))) continue;
                                        double dx = x - region.CenterX, dy = y - region.CenterY;
                                        if (Math.Abs(dx * c + dy * s) <= region.Width / 2 && Math.Abs(-dx * s + dy * c) <= region.Height / 2)
                                            support[r].Add(new OpenCvSharp.Point2f((float)(pixels.At<double>(i, 0) - camera.OffsetX),
                                                (float)(pixels.At<double>(i, 1) - camera.OffsetY)));
                                    }
                                }
                            }
                        }
                    }
                }
            }
            return support;
        }

        /// <summary>当前有效的胶宽检测方式：0 整胶，1 左侧，2 右侧。</summary>
        public static int GetGlueWidthSide(ImageSet imageSet)
        {
            return imageSet.isUseBaseLine && imageSet.isUseHalfGlueWidth ? imageSet.glueWidthSide : 0;
        }

        public static void GetGlueWidthRange(ImageSet imageSet, int side, out double minimum, out double maximum)
        {
            minimum = side == 1 ? imageSet.leftGlueWidthMin : side == 2 ? imageSet.rightGlueWidthMin : imageSet.widthMin;
            maximum = side == 1 ? imageSet.leftGlueWidthMax : side == 2 ? imageSet.rightGlueWidthMax : imageSet.widthMax;
        }

        private static bool IsRectangleHorizontal(double phi)
        {
            double normalizedPhi = phi % Math.PI;
            if (normalizedPhi >= Math.PI / 2)
                normalizedPhi -= Math.PI;
            else if (normalizedPhi < -Math.PI / 2)
                normalizedPhi += Math.PI;
            return Math.Abs(normalizedPhi) <= Math.PI / 4;
        }

        /// <summary>按最终检测区域的胶宽、胶高和面积判定结果。</summary>
        public static void judgeGlueResult(ImageSet imageSet,int scaleSize,double centerX,double centerY, double width, double height, double phi, double maxArea, out Data resultData, out BResult bResult)
        {
            resultData = new Data();
            bResult = new BResult();

            resultData.row = centerY;
            resultData.column = centerX;

            // 最小外接矩形的 width/height 是沿矩形自身方向的尺寸，
            // 转换为图像坐标系尺寸：竖直方向为 glueHeight，横向为 glueWidth。
            bool rectangleIsHorizontal = IsRectangleHorizontal(phi);
            resultData.glueHeight = (rectangleIsHorizontal ? height : width) / scaleSize;
            resultData.glueWidth = (rectangleIsHorizontal ? width : height) / scaleSize;
            resultData.glueWidthAngle = rectangleIsHorizontal ? phi : phi + Math.PI / 2;
            resultData.glueWidthSide = GetGlueWidthSide(imageSet);
            //resultData.glueArea = (heng ? width : height) / scaleSize;

            resultData.glueArea = maxArea / (scaleSize * scaleSize);
            if (resultData.glueHeight >= imageSet.heightMin && resultData.glueHeight <= imageSet.heightMax)
            {
                bResult.glueHeight = true;
            }
            GetGlueWidthRange(imageSet, resultData.glueWidthSide, out double widthMinimum, out double widthMaximum);
            if (resultData.glueWidth >= widthMinimum && resultData.glueWidth <= widthMaximum)
            {
                bResult.glueWidth = true;
            }
            if (resultData.glueArea >= imageSet.areaMin && resultData.glueArea <= imageSet.areaMax)
            {
                bResult.glueArea = true;
            }
            if (!bResult.glueHeight || !bResult.glueWidth || !bResult.glueArea)
            {
                bResult.Result = false;
            }
        }

        /// <summary>
        /// 轨迹分段，把多段线划分成指定段数
        /// </summary>
        /// <param name="XLDData"></param>
        /// <param name="divideCount"></param>
        /// <param name="rows"></param>
        /// <param name="cols"></param>
        /// <param name="angles"></param>
        public static void XLDDataDivide(XLDData XLDData, int divideCount, out List<double> rows,
            out List<double> cols, out List<double> angles)
        {
            rows = new List<double>();
            cols = new List<double>();
            angles = new List<double>();
            if (XLDData.ControlRows.Length >= 2)
            {
                using (Mat inputPointMat = Mat.Zeros(XLDData.ControlRows.Length, 2, MatType.CV_64FC1))
                using (Mat dividedPoints = new Mat())
                {
                    for (int i = 0; i < XLDData.ControlRows.Length; i++)
                    {
                        inputPointMat.At<double>(i, 0) = XLDData.ControlCols[i];
                        inputPointMat.At<double>(i, 1) = XLDData.ControlRows[i];
                    }

                    dividePolyline(inputPointMat.CvPtr, divideCount, dividedPoints.CvPtr);
                    for (int i = 0; i < divideCount; i++)
                    {
                        cols.Add(dividedPoints.At<double>(i, 0));
                        rows.Add(dividedPoints.At<double>(i, 1));
                        angles.Add(dividedPoints.At<double>(i, 2));
                    }
                }
            }
        }
        public static void printPoint(Mat Points,string Name)
        { 
            Console.WriteLine(Name+":");
            for (int i = 0; i < Points.Rows; i++)
            {
                string meg = $"point {i}:(";
                for (int j = 0; j < Points.Cols; j++)
                {
                    meg += $"{Points.At<double>(i,j)},";
                }
                meg += ")";
                Console.WriteLine(meg);
            }
        }

        /// <summary>
        /// 点坐标转换，从相机转为激光坐标系和机器人坐标系.眼在手上输出的是机器坐标系下的点云坐标；眼在手外输出的是法兰盘坐标系下的点云位置。
        /// 眼在手上时，输出objToBase
        /// 眼在手上时，输出objToTool
        /// </summary>
        /// <param name="imagePoint"></param>
        /// <param name="hCamPar"></param>
        /// <param name="LightInCam"></param>
        /// <param name="LightToCam"></param>
        /// <param name="CamToTool"></param>
        /// 眼在手上时，应该调用CamToTool
        /// 眼在手外时，应该调用CamToBase
        /// <param name="robotPose"></param>
        /// 眼在手上时，应该调用robotPose
        /// 眼在手外时，应该调用robotPoseInv
        /// <param name="lightXY"></param>
        /// <param name="robotX"></param>
        /// <param name="robotY"></param>
        /// <param name="robotZ"></param>
        public static void pointTransform2CamAndRobot(Mat imagePoint, CameraParameters hCamPar, PoseParameters LightInCam,
            Mat LightToCam, Mat CamToTool, PoseParameters robotPose, out Mat lightXY, out List<double> robotX, out List<double> robotY,
            out List<double> robotZ)
        {
            // 转激光坐标系。lightXY 是输出结果，由调用方负责释放。
            GetXY(hCamPar, LightInCam, imagePoint, out lightXY);

            using (Mat lightXY4 = Mat.Zeros(lightXY.Rows, 4, MatType.CV_64FC1))
            using (Mat ones = Mat.Ones(lightXY.Rows, 1, MatType.CV_64FC1))
            using (Mat lightXY4Col3 = lightXY4.Col(3))
            using (Mat lightXY4XY = lightXY4[new OpenCvSharp.Rect(0, 0, 2, lightXY4.Rows)])
            using (Mat camXY4 = new Mat())
            using (Mat toolXY4 = new Mat())
            using (Mat robotXY4 = new Mat())
            using (Mat toolToRobot = new Mat())
            {
                ones.CopyTo(lightXY4Col3);
                lightXY.CopyTo(lightXY4XY);

                affineTransPoint3d(lightXY4.CvPtr, camXY4.CvPtr, LightToCam.CvPtr, false);
                affineTransPoint3d(camXY4.CvPtr, toolXY4.CvPtr, CamToTool.CvPtr, false);


                robotX = new List<double>();
                robotY = new List<double>();
                robotZ = new List<double>();

                if (robotPose != null)
                {
                    Vision.poseToHomMat3d(robotPose.PoseType, robotPose.x, robotPose.y, robotPose.z,
                   robotPose.rx, robotPose.ry, robotPose.rz, toolToRobot.CvPtr);
                    Vision.affineTransPoint3d(toolXY4.CvPtr, robotXY4.CvPtr, toolToRobot.CvPtr, false);

                  
                    for (int i = 0; i < robotXY4.Rows; i++)
                    {
                        robotX.Add(robotXY4.At<double>(i, 0));
                        robotY.Add(robotXY4.At<double>(i, 1));
                        robotZ.Add(robotXY4.At<double>(i, 2));
                    }
                }
               
            }
        }
        /// <summary>
        /// 点坐标转换，从相机转为激光坐标系和机器人坐标系.眼在手上输出的是机器坐标系下的点云坐标；眼在手外输出的是法兰盘坐标系下的点云位置。
        /// 眼在手上时，输出objToBase
        /// 眼在手上时，输出objToTool
        /// </summary>
        /// <param name="lightXY"></param>
        /// <param name="LightToCam"></param>
        /// <param name="CamToTool"></param>
        /// 眼在手上时，应该调用CamToTool
        /// 眼在手外时，应该调用CamToBase
        /// <param name="robotPose"></param>
        /// 眼在手上时，应该调用robotPose
        /// 眼在手外时，应该调用robotPoseInv
        /// <param name="robotX"></param>
        /// <param name="robotY"></param>
        /// <param name="robotZ"></param>
        public static void pointTransform2LightAndRobot(Mat lightXY,
            Mat LightToCam, Mat CamToTool, PoseParameters robotPose, out List<double> robotX, out List<double> robotY,
            out List<double> robotZ)
        {
            using (Mat lightXY4 = Mat.Zeros(lightXY.Rows, 4, MatType.CV_64FC1))
            using (Mat ones = Mat.Ones(lightXY.Rows, 1, MatType.CV_64FC1))
            using (Mat lightXY4Col3 = lightXY4.Col(3))
            using (Mat lightXY4XY = lightXY4[new OpenCvSharp.Rect(0, 0, 2, lightXY4.Rows)])
            using (Mat camXY4 = new Mat())
            using (Mat toolXY4 = new Mat())
            using (Mat robotXY4 = new Mat())
            using (Mat toolToRobot = new Mat())
            {
                ones.CopyTo(lightXY4Col3);
                lightXY.CopyTo(lightXY4XY);

                affineTransPoint3d(lightXY4.CvPtr, camXY4.CvPtr, LightToCam.CvPtr, false);
                affineTransPoint3d(camXY4.CvPtr, toolXY4.CvPtr, CamToTool.CvPtr, false);

                Vision.poseToHomMat3d(robotPose.PoseType, robotPose.x, robotPose.y, robotPose.z,
                    robotPose.rx, robotPose.ry, robotPose.rz, toolToRobot.CvPtr);
                Vision.affineTransPoint3d(toolXY4.CvPtr, robotXY4.CvPtr, toolToRobot.CvPtr, false);

                robotX = new List<double>();
                robotY = new List<double>();
                robotZ = new List<double>();
                for (int i = 0; i < robotXY4.Rows; i++)
                {
                    robotX.Add(robotXY4.At<double>(i, 0));
                    robotY.Add(robotXY4.At<double>(i, 1));
                    robotZ.Add(robotXY4.At<double>(i, 2));
                }
            }
        }
        /// <summary>
        /// 用于显示和矫正计算，要结合激光和相机的夹角，进行
        /// </summary>
        /// <param name="lightXYcut"></param>
        /// <param name="cutSet"></param>
        /// <param name="XY_10um"></param>
        public static void scalePoint(Mat lightXYcut, CutSet cutSet, double lightAngle, out Mat XY_10um)
        {
            XY_10um = new Mat(lightXYcut.Size(), lightXYcut.Type());

            using (Mat inputX = lightXYcut.Col(0))
            using (Mat outputX = XY_10um.Col(0))
            {
                Cv2.Multiply(inputX, new Scalar(1000 * cutSet.scaleSize), outputX);
                Cv2.Add(outputX, new Scalar(cutSet.ShowWidth * cutSet.scaleSize / 2), outputX);
            }

            using (Mat inputY = lightXYcut.Col(1))
            using (Mat outputY = XY_10um.Col(1))
            {
                Cv2.Multiply(inputY,
                    new Scalar(1000 * cutSet.scaleSize * Math.Cos(lightAngle / 180 * Math.PI)), outputY);
                Cv2.Add(outputY, new Scalar(cutSet.ShowHeight * cutSet.scaleSize / 2), outputY);
            }
        }
        /// <summary>
        /// 检测轮廓相邻点之间的最大间隔是否超过气泡检测阈值。
        /// 存在任意相邻点间隔大于阈值时返回 false；点数不足两个时视为通过。
        /// </summary>
        /// <param name="points">按轮廓顺序排列的 N×2 点矩阵，列 0 为横向坐标，列 1 为竖直坐标。</param>
        /// <param name="maxAllowedDistance">允许的最大点间隔，单位与 points 一致。</param>
        /// <param name="maxDistance">检测到的相邻点最大间隔。</param>
        /// <param name="startX">最大间隔起点的横向坐标。</param>
        /// <param name="startY">最大间隔起点的竖直坐标。</param>
        /// <param name="endX">最大间隔终点的横向坐标。</param>
        /// <param name="endY">最大间隔终点的竖直坐标。</param>
        /// <param name="gapPointValid">是否成功记录了最大间隔对应的两个点。</param>
        /// <returns>所有相邻点间隔均不超过阈值时返回 true，否则返回 false。</returns>
        public static bool DetectBubble(Mat points, double maxAllowedDistance,
            out double maxDistance, out double startX, out double startY,
            out double endX, out double endY, out bool gapPointValid)
        {
            maxDistance = 0;
            startX = 0;
            startY = 0;
            endX = 0;
            endY = 0;
            gapPointValid = false;
            if (points == null || points.Empty() || points.Rows < 2)
            {
                return true;
            }

            if (points.Cols < 2 || double.IsNaN(maxAllowedDistance) ||
                double.IsInfinity(maxAllowedDistance) || maxAllowedDistance < 0)
            {
                return false;
            }

            for (int index = 1; index < points.Rows; index++)
            {
                double dx = points.At<double>(index, 0) - points.At<double>(index - 1, 0);
                double dy = points.At<double>(index, 1) - points.At<double>(index - 1, 1);
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (double.IsNaN(distance) || double.IsInfinity(distance))
                {
                    return false;
                }

                if (distance > maxDistance)
                {
                    maxDistance = distance;
                    startX = points.At<double>(index - 1, 0);
                    startY = points.At<double>(index - 1, 1);
                    endX = points.At<double>(index, 0);
                    endY = points.At<double>(index, 1);
                    gapPointValid = true;
                }
            }

            return maxDistance <= maxAllowedDistance;
        }

        /// <summary>
        /// 执行单帧涂胶及气泡检测；启用独立 ROI 时先筛选去噪前的物理点，再单独去噪。
        /// 基准线仍使用完整输入轮廓或已拟合直线，ROI 配置及点集错误明确返回 NG 并清空旧区域。
        /// </summary>
        /// <param name="OutLine">完整的检测轮廓，可已去噪，供旧坐标基准框选点；关闭独立 ROI 时也用于涂胶检测。</param>
        /// <param name="imageSet">当前图片检测配置，不允许为空；调用期间不得并发修改。</param>
        /// <param name="cutSet">当前检测段配置，scaleSize 表示每毫米的轮廓坐标单位。</param>
        /// <param name="singleFrameExistGlue">输出本帧是否检出有效胶区域，失败时为 false。</param>
        /// <param name="resultData">输出尺寸、基准线、气泡结果及 ROI 错误；替换旧结果。</param>
        /// <param name="bResult">输出尺寸和整体判定；ROI 无效或轮廓不足时整体为 NG。</param>
        /// <param name="outMaxRegion">接收胶区域点的 Mat，须已创建且由调用方释放；失败时清空。</param>
        /// <param name="outRegionRectangle2">接收胶外接矩形的 Mat，须已创建且由调用方释放；失败时清空。</param>
        /// <param name="bubblePoints">完整的、已矫正但未去噪的轮廓；独立 ROI 启用时必须与原图点逐行对应。</param>
        /// <param name="detectionTrace">可选的同步诊断回调，在调用线程执行；为空时不回调。</param>
        /// <param name="baseLine">原图基准框拟合并转换到本次物理坐标的直线；旧轮廓坐标模式可为空。</param>
        /// <param name="glueRoi">本帧原图点筛选索引，关闭独立 ROI 时可为空；启用后缺失或无效均判 NG。</param>
        /// <remarks>只释放本方法创建的临时 Mat；调用方须独占输出对象，并保证输入 Mat 在调用期间有效。</remarks>
        public static void singleFrameDetAndResult(Mat OutLine,ImageSet imageSet,CutSet cutSet, ref bool singleFrameExistGlue, ref Data resultData, ref BResult bResult, ref Mat outMaxRegion, ref Mat outRegionRectangle2, Mat bubblePoints = null, Action<string> detectionTrace = null, BaseLineResult baseLine = null, ImageGlueRoiSelection glueRoi = null)
        {
            if (!imageSet.isUseGlueRoi)
            {
                DetectFrameContours(OutLine, OutLine, imageSet, cutSet, ref singleFrameExistGlue, ref resultData,
                    ref bResult, ref outMaxRegion, ref outRegionRectangle2, bubblePoints, detectionTrace, baseLine);
                return;
            }

            string error = glueRoi == null ? "缺少独立涂胶检测 ROI 的原图点索引，请重新提取当前图片轮廓。" : glueRoi.Error;
            if (error == null)
            {
                Mat filtered = null;
                try
                {
                    using (Mat selected = glueRoi.Select(bubblePoints))
                    {
                        if (imageSet.离散去噪)
                            TrajectoryDiscreteFilter(selected, out filtered, imageSet.分段距离 * cutSet.scaleSize, imageSet.成段点数);
                        else
                            filtered = selected.Clone();
                        if (filtered.Empty())
                            error = "独立涂胶检测 ROI 内去噪后的轮廓为空，请调整蓝色框或去噪参数。";
                        else
                        {
                            DetectFrameContours(OutLine, filtered, imageSet, cutSet, ref singleFrameExistGlue, ref resultData,
                                ref bResult, ref outMaxRegion, ref outRegionRectangle2, selected, detectionTrace, baseLine);
                            return;
                        }
                    }
                }
                catch (InvalidOperationException ex)
                {
                    error = ex.Message;
                }
                finally { filtered?.Dispose(); }
            }
            singleFrameExistGlue = false;
            outMaxRegion.Create(0, 0, MatType.CV_64FC1);
            outRegionRectangle2.Create(0, 0, MatType.CV_64FC1);
            resultData = new Data { glueRoiError = error, glueWidthSide = GetGlueWidthSide(imageSet) };
            bResult = new BResult { Result = false, glueWidth = false, glueHeight = false, glueArea = false, bubbleResult = false };
            detectionTrace?.Invoke(error);
        }

        /// <summary>用完整轮廓拟合基准线，再仅对指定涂胶轮廓执行高度筛选、半侧选择和尺寸判定。</summary>
        /// <param name="OutLine">完整轮廓，仅旧坐标基准框拟合使用；不受独立涂胶框限制。</param>
        /// <param name="gluePoints">本次涂胶检测轮廓，与基准线使用同一坐标系，已完成必要的 ROI 筛选及去噪。</param>
        /// <param name="imageSet">当前图片检测参数，调用期间不得并发修改。</param>
        /// <param name="cutSet">检测段配置，提供坐标单位与毫米的换算倍数。</param>
        /// <param name="singleFrameExistGlue">输出是否检出正面积的有效胶区域。</param>
        /// <param name="resultData">输出测量数据和本次基准拟合点快照，替换调用方的旧结果。</param>
        /// <param name="bResult">输出各检测项和整体判定。</param>
        /// <param name="outMaxRegion">输出胶区域，Mat 由调用方创建并释放。</param>
        /// <param name="outRegionRectangle2">输出胶外接矩形，Mat 由调用方创建并释放。</param>
        /// <param name="bubblePoints">气泡检测的去噪前轮廓；为空时使用 gluePoints。</param>
        /// <param name="detectionTrace">可为空的诊断回调，同步在当前线程执行。</param>
        /// <param name="baseLine">可为空的原图基准线结果，坐标必须与 gluePoints 一致。</param>
        /// <remarks>临时筛选点在方法内释放；不拥有输入 Mat，输出对象不得被其他线程同时读写。</remarks>
        private static void DetectFrameContours(Mat OutLine, Mat gluePoints, ImageSet imageSet, CutSet cutSet, ref bool singleFrameExistGlue, ref Data resultData, ref BResult bResult, ref Mat outMaxRegion, ref Mat outRegionRectangle2, Mat bubblePoints, Action<string> detectionTrace, BaseLineResult baseLine)
        {

            bool existGlue = false;
            double centerX = 0;
            double centerY = 0;
            double phi = 0;
            double width = 0;
            double height = 0;
            double maxArea = 0;
            double item0 = 0;
            double item1 = 0;
            double item2 = 0;
            double item3 = 0;
            int glueWidthSide = GetGlueWidthSide(imageSet);
            BaseLineResult fittedBaseLine = null;
            singleFrameExistGlue = false;

           
            //////开始检测
            //Stopwatch stopwatch = new Stopwatch();
            //stopwatch.Start();



            if (imageSet.isUseBaseLine)
            {
                // 拟合点提取和基准线筛选均为本次检测的临时 Mat。
                using (Mat selectBaseLinePoints1 = new Mat())
                using (Mat selectBaseLinePoints2 = new Mat())
                using (Mat selectBaseLinePoints = new Mat())
                using (Mat selectSpongeStripPoints = new Mat())
                using (Mat selectRangePoints = new Mat())
                {
                    int baselineStatus;
                    if (imageSet.baseLineInImageCoordinates)
                    {
                        baselineStatus = baseLine != null && baseLine.IsValid ? 0 : -1;
                        if (baselineStatus == 0)
                        {
                            item0 = baseLine.Vx; item1 = baseLine.Vy; item2 = baseLine.X; item3 = baseLine.Y;
                            fittedBaseLine = baseLine;
                        }
                        else detectionTrace?.Invoke(baseLine?.Error ?? "本帧缺少由原图基准框计算的基准线。");
                    }
                    else
                    {
                        Vision.GetPointsInRotatedRect(OutLine.CvPtr, selectBaseLinePoints1.CvPtr,
                            imageSet.baseLineRegion1.CenterX, imageSet.baseLineRegion1.CenterY,
                            imageSet.baseLineRegion1.Width, imageSet.baseLineRegion1.Height,
                            imageSet.baseLineRegion1.Angle);

                        Vision.GetPointsInRotatedRect(OutLine.CvPtr, selectBaseLinePoints2.CvPtr,
                            imageSet.baseLineRegion2.CenterX, imageSet.baseLineRegion2.CenterY,
                            imageSet.baseLineRegion2.Width, imageSet.baseLineRegion2.Height,
                            imageSet.baseLineRegion2.Angle);

                        Cv2.VConcat(selectBaseLinePoints1, selectBaseLinePoints2, selectBaseLinePoints);
                        detectionTrace?.Invoke($"基准线框内 {selectBaseLinePoints1.Rows}+{selectBaseLinePoints2.Rows} 点");

                        float disThre = 0.5f;
                        baselineStatus = FitBaseLineBeforeSizeCorrection(selectBaseLinePoints, imageSet,
                            disThre * cutSet.scaleSize, out fittedBaseLine);
                        if (baselineStatus == 0)
                        {
                            item0 = fittedBaseLine.Vx; item1 = fittedBaseLine.Vy;
                            item2 = fittedBaseLine.X; item3 = fittedBaseLine.Y;
                        }
                    }
                    if (baselineStatus != 0)
                    {
                        detectionTrace?.Invoke($"基准线拟合失败（状态 {baselineStatus}）");
                        outMaxRegion.Create(0, 0, MatType.CV_64FC1);
                        outRegionRectangle2.Create(0, 0, MatType.CV_64FC1);
                        resultData = new Data { glueWidthSide = glueWidthSide };
                        bResult = new BResult { Result = false };
                        return;
                    }

                    Vision.FilterPointsByLine(gluePoints.CvPtr, item0, item1, item2, item3,
                        imageSet.distBaseLineThre * cutSet.scaleSize, selectSpongeStripPoints.CvPtr);
                    detectionTrace?.Invoke($"忽略高度 {imageSet.distBaseLineThre:F3} mm 后剩 {selectSpongeStripPoints.Rows} 点");

                    Vision.FilterPointsByLineRange(selectSpongeStripPoints.CvPtr, item0, item1, item2, item3,
                        imageSet.distBaseLineRangeLower * cutSet.scaleSize,
                        imageSet.distBaseLineRangeUpper * cutSet.scaleSize, selectRangePoints.CvPtr);
                    detectionTrace?.Invoke($"屏蔽区间 [{imageSet.distBaseLineRangeLower:F3}, {imageSet.distBaseLineRangeUpper:F3}] mm 后剩 {selectRangePoints.Rows} 点");

                    if (glueWidthSide == 0)
                    {
                        int status = Vision.glueDet(selectRangePoints.CvPtr, item0, item1, item2, item3,
                            out existGlue, out centerX, out centerY, out phi, out width, out height,
                            out maxArea, outMaxRegion.CvPtr, outRegionRectangle2.CvPtr);
                        if (!existGlue || maxArea <= 0)
                            detectionTrace?.Invoke($"整胶区域构建失败（状态 {status}）");
                    }
                    else
                    {
                        // 半侧筛选后直接检测，全部尺寸、中心和显示区域均使用所选半侧结果。
                        using (Mat sidePoints = new Mat())
                        {
                            outMaxRegion.Create(0, 0, MatType.CV_64FC1);
                            outRegionRectangle2.Create(0, 0, MatType.CV_64FC1);
                            int sideStatus = Vision.FilterGlueSideBeforeSizeCorrection(selectRangePoints, imageSet,
                                item0, item1, item2, item3, glueWidthSide, sidePoints);
                            detectionTrace?.Invoke($"{(glueWidthSide == 1 ? "左" : "右")}侧筛选后 {sidePoints.Rows} 点（状态 {sideStatus}）");
                            if (sideStatus == 0 && !sidePoints.Empty())
                            {
                                int status = Vision.glueDet(sidePoints.CvPtr, item0, item1, item2, item3,
                                    out existGlue, out centerX, out centerY, out phi,
                                    out width, out height, out maxArea,
                                    outMaxRegion.CvPtr, outRegionRectangle2.CvPtr);
                                if (!existGlue || maxArea <= 0)
                                    detectionTrace?.Invoke($"半侧区域构建失败（状态 {status}）");
                                existGlue = existGlue && maxArea > 0;
                            }
                            if (!existGlue)
                            {
                                // 半侧检测失败时清空本次区域，不能退回整胶区域或沿用上一帧结果。
                                outMaxRegion.Create(0, 0, MatType.CV_64FC1);
                                outRegionRectangle2.Create(0, 0, MatType.CV_64FC1);
                            }
                        }
                    }
                }
            }
            else
            {
                int status = Vision.singleFrameDet(gluePoints.CvPtr, out existGlue, out centerX, out centerY, out phi, out width, out height, out maxArea,
                outMaxRegion.CvPtr, outRegionRectangle2.CvPtr, imageSet.isUseAngleOpt, false);
                if (!existGlue || maxArea <= 0)
                    detectionTrace?.Invoke($"轮廓 {OutLine.Rows} 点，区域构建失败（状态 {status}）");
            }

            //stopwatch.Stop();
            ////结束检测
            //TimeSpan elapsedTime = stopwatch.Elapsed;
            //double useTime = elapsedTime.TotalMilliseconds;

            //Console.WriteLine($"singleFrameDet use time:{useTime}ms");

            // 气泡检测使用修正后的原始轮廓点，避免离散滤波掩盖点间大间隔。
            bool bubbleResult = true;
            double bubblePointDistance = 0;
            double bubbleGapStartX = 0;
            double bubbleGapStartY = 0;
            double bubbleGapEndX = 0;
            double bubbleGapEndY = 0;
            bool bubbleGapPointValid = false;
            double bubblePointDistanceThreshold = imageSet.bubblePointMinDistance * cutSet.scaleSize;
            if (imageSet.isUseBubbleDet)
            {
                bubbleResult = DetectBubble(bubblePoints ?? gluePoints, bubblePointDistanceThreshold,
                    out bubblePointDistance, out bubbleGapStartX, out bubbleGapStartY,
                    out bubbleGapEndX, out bubbleGapEndY, out bubbleGapPointValid);
            }

            bResult = new BResult();
            resultData = new Data();

            if (existGlue && maxArea > 0)
            {
                //stopwatch = new Stopwatch();
                //stopwatch.Start();

                singleFrameExistGlue = true;
                Vision.judgeGlueResult(imageSet, cutSet.scaleSize, centerX, centerY, width, height, phi, maxArea, out resultData, out bResult);

                ////结束检测
                //elapsedTime = stopwatch.Elapsed;
                //useTime = elapsedTime.TotalMilliseconds;
                //Console.WriteLine($"judgeGlueResult use time:{useTime}");
            }
            else
            {
                bResult.Result = false;
            }

            // 未检出涂胶时也保留基准线，供结果界面显示屏蔽区间。
            resultData.item0 = item0;
            resultData.item1 = item1;
            resultData.item2 = item2;
            resultData.item3 = item3;
            resultData.baseLineFit = fittedBaseLine;
            resultData.glueWidthSide = glueWidthSide;



            // 保存气泡检测结果和阈值，供主流程、结果记录及 ShowImageData 使用。
            resultData.bubbleResult = bubbleResult;
            resultData.bubblePointDistance = bubblePointDistance;
            resultData.bubblePointDistanceThreshold = bubblePointDistanceThreshold;
            resultData.bubbleGapPointValid = bubbleGapPointValid;
            resultData.bubbleGapStartX = bubbleGapStartX;
            resultData.bubbleGapStartY = bubbleGapStartY;
            resultData.bubbleGapEndX = bubbleGapEndX;
            resultData.bubbleGapEndY = bubbleGapEndY;
            bResult.bubbleResult = bubbleResult;
            if (!bubbleResult)
            {
                bResult.Result = false;
            }
        }

        public static PoseParameters PoseInv(PoseParameters robotPose)
        {
            PoseParameters BaseInTool = new PoseParameters();
            using (Mat ToolToBase = new Mat())
            {
                Vision.poseToHomMat3d(robotPose.PoseType, robotPose.x, robotPose.y, robotPose.z,
                    robotPose.rx, robotPose.ry, robotPose.rz, ToolToBase.CvPtr);
                using (Mat BaseToTool = ToolToBase.Inv())
                {
                    BaseInTool.PoseType = robotPose.PoseType;
                    Vision.HomMat3dToPose(BaseInTool.PoseType, out double centerX, out double centerY,
                        out double centerZ, out double centerRX, out double centerRY, out double centerRZ,
                        BaseToTool.CvPtr);

                    BaseInTool.x = centerX;
                    BaseInTool.y = centerY;
                    BaseInTool.z = centerZ;
                    BaseInTool.rx = centerRX;
                    BaseInTool.ry = centerRY;
                    BaseInTool.rz = centerRZ;
                }
            }
            return BaseInTool;
        }
    }
    //public struct Point3D
    //{
    //    public double X;
    //    public double Y;
    //    public double Z;
    //    public Point3D(double x, double y, double z)
    //    {
    //        X = x;
    //        Y = y;
    //        Z = z;
    //    }
    //}

    public class Setting : IDisposable
    {
        public string ErrMsg => _errMsg;
        string _errMsg = string.Empty;

        public string Name;
        /// <summary>
        /// 各段参数
        /// </summary>
        public List<CutSet> CutSets = new List<CutSet>();

        //其他参数
        public OtherSet OtherSet = new OtherSet();

        //3d映射2d参数
        public ProjectionMapper mapper = new ProjectionMapper();


        //数模图
        public Mat image = new Mat();
        public List<XLDData> XLDDatas = new List<XLDData>();

        public Setting(string name)
        {
            this.Name = name;
        }

        public void Dispose()
        {
            image?.Dispose();
            image = null;
        }

        public bool Load()
        {
            string basePath = AppDomain.CurrentDomain.BaseDirectory + "Data\\Project\\" + Name + "\\";
            if (!Load(basePath))
            {
                string err = _errMsg;
                string basePath_bak = AppDomain.CurrentDomain.BaseDirectory + "Data\\Project\\" + Name + "_bak\\";
                if (!Load(basePath_bak))
                {
                    _errMsg = err;
                    return false;
                }
                else
                {
                    CopyDirectory(basePath_bak, basePath);
                }
            }
            return true;
        }

        private bool Load(string basePath)
        {
            _errMsg = string.Empty;
            image?.Dispose();
            image = null;
            bool result0 = true;
            try
            {
                string fPath = basePath + "OtherSet.xml";
                if (File.Exists(fPath))
                {
                    XmlSerializer xml = new XmlSerializer(OtherSet.GetType());
                    using (FileStream stream = new FileStream(fPath, FileMode.Open))
                    {
                        OtherSet = (OtherSet)xml.Deserialize(stream);
                    }
                    if (OtherSet == null)
                    {
                        OtherSet = new OtherSet();
                        result0 = false;
                        _errMsg += "\r\n" + fPath + _3DLaserGlueInspection.Resources.LanguageDict.FileFormatException;
                    }
                }
                else
                {
                    _errMsg += "\r\n" + fPath + _3DLaserGlueInspection.Resources.LanguageDict.FileDoesNotExist;
                    result0 = false;
                }
            }
            catch (Exception ex)
            {
                _errMsg += "\r\n" + ex.ToString();
                result0 = false;
            }

            bool result1 = true;
            try
            {
                CutSets = new List<CutSet>();
                string fPath = basePath + "CutSet.xml";
                if (File.Exists(fPath))
                {
                    XmlSerializer xml = new XmlSerializer(CutSets.GetType());
                    using (FileStream stream = new FileStream(fPath, FileMode.Open))
                    {
                        CutSets = (List<CutSet>)xml.Deserialize(stream);
                    }
                    if (CutSets == null)
                    {
                        CutSets = new List<CutSet>();
                        result1 = false;
                        _errMsg += "\r\n" + fPath + _3DLaserGlueInspection.Resources.LanguageDict.FileFormatException;
                    }

                    // 反序列化成功后，逐个检查
                    foreach (var cutSet in CutSets)
                    {
                        cutSet.AfterDeserialize();
                    }
                }
                else
                {
                    _errMsg += "\r\n" + fPath + _3DLaserGlueInspection.Resources.LanguageDict.FileDoesNotExist;
                    result1 = false;
                }
            }
            catch (Exception ex)
            {
                _errMsg += "\r\n" + ex.ToString();
                result1 = false;
            }

            bool result2 = true;
            try
            {
                string fPath = basePath + "Image.png";
                if (File.Exists(fPath))
                {
                    image = new Mat(fPath, (ImreadModes)(-1));
                }
                else
                {
                    _errMsg += "\r\n" + fPath + _3DLaserGlueInspection.Resources.LanguageDict.FileDoesNotExist;
                    result2 = false;
                }
            }
            catch (Exception ex)
            {
                _errMsg += "\r\n" + ex.ToString();
                result2 = false;
            }

            bool result3 = true;
            try
            {
                XLDDatas = new List<XLDData>();
                string fPath = basePath + "XLDData.xml";
                if (File.Exists(fPath))
                {
                    XmlSerializer xml = new XmlSerializer(XLDDatas.GetType());
                    using (FileStream stream = new FileStream(fPath, FileMode.Open))
                    {
                        XLDDatas = (List<XLDData>)xml.Deserialize(stream);
                    }
                    if (XLDDatas == null)
                    {
                        XLDDatas = new List<XLDData>();
                        result3 = false;
                        _errMsg += "\r\n" + fPath + _3DLaserGlueInspection.Resources.LanguageDict.FileFormatException;
                    }
                }
                else
                {
                    _errMsg += "\r\n" + fPath + _3DLaserGlueInspection.Resources.LanguageDict.FileDoesNotExist;
                    result3 = false;
                }
            }
            catch (Exception ex)
            {
                _errMsg += "\r\n" + ex.ToString();
                result3 = false;
            }


            bool result4 = true;
            try
            {
                //XLDDatas = new List<XLDData>();
                string fPath = basePath + "ProjectMapping.json";
                if (File.Exists(fPath))
                {

                    result4 = mapper.LoadFromFile(fPath);
                }
                else
                {
                    _errMsg += "\r\n" + fPath + _3DLaserGlueInspection.Resources.LanguageDict.FileDoesNotExist;
                    result4 = false;
                }
            }
            catch (Exception ex)
            {
                _errMsg += "\r\n" + ex.ToString();
                result4 = false;
            }

            return result0 && result1 && result2 && result3 && result4;
        }

        public bool Save()
        {
            bool result = true;

            string basePath = AppDomain.CurrentDomain.BaseDirectory + "Data\\Project\\" + Name + "\\";
            try
            {
                if (!Directory.Exists(basePath))
                {
                    Directory.CreateDirectory(basePath);
                }
                {
                    string fPath = basePath + "OtherSet.xml";
                    XmlSerializer xml = new XmlSerializer(OtherSet.GetType());
                    using (FileStream stream = new FileStream(fPath, FileMode.Create))
                    {
                        xml.Serialize(stream, OtherSet);
                    }
                }
                {
                    string fPath = basePath + "CutSet.xml";
                    XmlSerializer xml = new XmlSerializer(CutSets.GetType());
                    using (FileStream stream = new FileStream(fPath, FileMode.Create))
                    {
                        xml.Serialize(stream, CutSets);
                    }
                }
                {
                    string fPath = basePath + "Image.png";
                    if (image!= null && !image.Empty())
                    {
                        Cv2.ImWrite(fPath, image);
                    }
                }
                {
                    string fPath = basePath + "XLDData.xml";
                    XmlSerializer xml = new XmlSerializer(XLDDatas.GetType());
                    using (FileStream stream = new FileStream(fPath, FileMode.Create))
                    {
                        xml.Serialize(stream, XLDDatas);
                    }
                }


                {
                    if (mapper.isCalib())
                    {
                        //XLDDatas = new List<XLDData>();
                        string fPath = basePath + "ProjectMapping.json";
                        result &= mapper.SaveToFile(fPath);
                    }
                   
                }
                    
               
            }
            catch (Exception ex)
            {
                result = false;
                _errMsg = ex.ToString();
            }

            if (result)
            {
                string destPath = AppDomain.CurrentDomain.BaseDirectory + "Data\\Project\\" + Name + "_bak";
                if (Directory.Exists(destPath))
                {
                    Directory.Delete(destPath, true);
                }
                CopyDirectory(basePath, destPath);
            }

            return result;
        }

        private void CopyDirectory(string sourcePath, string destPath)
        {
            string floderName = Path.GetFileName(sourcePath);
            DirectoryInfo di = Directory.CreateDirectory(Path.Combine(destPath, floderName));
            string[] files = Directory.GetFileSystemEntries(sourcePath);

            foreach (string file in files)
            {
                if (Directory.Exists(file))
                {
                    CopyDirectory(file, di.FullName);
                }
                else
                {
                    File.Copy(file, Path.Combine(di.FullName, Path.GetFileName(file)), true);
                }
            }
        }
    }

    /// <summary>
    /// 保存单个产品的图片存储选项和每日磁盘清理时间，由产品目录中的 OtherSet.xml 持久化。
    /// 图片按保存根目录、产品名、日期分层存放；清理服务合并同一磁盘的保存目录，保留当天数据。
    /// </summary>
    /// <remarks>此类型只保存配置，不持有文件句柄。设置窗口修改实例，后台服务重新读取已保存的 XML，避免并发共享可变配置。</remarks>
    [Serializable]
    public class OtherSet
    {
        /// <summary>是否保存检测结果为 NG 的图片及配套姿态数据。</summary>
        public bool SaveNGImage = true;
        /// <summary>是否保存检测结果为 OK 的图片及配套姿态数据。</summary>
        public bool SaveOKImage = true;
        /// <summary>图片保存根目录；其下依次为产品名、yyyy-MM-dd 日期及检测记录目录。</summary>
        public string SaveImagePath = "D:\\image";
        /// <summary>每日自动清理的本地小时，范围为 0～23；旧配置缺省为 18。</summary>
        public int ImageCleanupHour = 18;
        /// <summary>每日自动清理的分钟，范围为 0～59；旧配置缺省为 30。</summary>
        public int ImageCleanupMinute = 30;
    }

    /// <summary>
    /// 保存一个检测段的显示、胶长及各相机逐位置检测参数；所有业务起止 ID 均为固定参数 ID。
    /// 各相机的起点基准独立保存，实际图片映射由每次采集或离线数据集临时计算。
    /// </summary>
    /// <remarks>通过车型配置持久化；UI 修改后应使用 Clone 为后台检测提供独立参数快照。</remarks>
    [Serializable]
    public class CutSet
    {
        public string Name;
        // 参数位置数量；未定义起点时同时沿用原有采集数量上限。
        public int ImageNum = 0;
        /// <summary>
        /// 各相机的涂胶起点基准，索引与 imageSet 的相机索引一致；空项表示未定义起点。
        /// 这里只保存参数起点及参考坐标，实际图片编号的临时偏移不写入车型配置。
        /// </summary>
        public ImageStartReference[] ImageStartReferences = new ImageStartReference[4];
        /// <summary>启用按 Cam1 时间对齐并按胶向选择相机的截面融合；旧车型配置默认关闭。</summary>
        public bool UseLaserSectionFusion;
        /// <summary>主相机原始投影夹角超过此值时尝试融合，单位为度，有效范围为 0～180。</summary>
        public double LaserSectionFusionAngle = 35;
        /// <summary>拟合胶向使用的连续 Cam1 中心点数，包含当前帧。至少为 2，旧配方默认使用 5 点。</summary>
        public int LaserSectionCenterPointCount = 5;
        //相机启用情况
        public bool Cam1Enabled = true;
        public bool Cam2Enabled = true;
        public bool Cam3Enabled = true;
        public bool Cam4Enabled = true;

        public static int CamCount = 4; //不用变，最多4个相机
        public List<bool> CamEnabled;
        //显示画布大小
        public int ShowWidth = 50;//mm
        public int ShowHeight = 50;
        /// <summary>二维结果的横向绘制偏移，单位为毫米；正值向右，旧配置缺省为零。</summary>
        public double ShowOffsetX = 0;
        /// <summary>二维结果的纵向绘制偏移，单位为毫米；正值向下，旧配置缺省为零。</summary>
        public double ShowOffsetY = 0;
        //3D颜色范围
        public double ShowColorMax = 100;//mm
        public double ShowColorMin = -100;
        //标识大小
        public int Size = 3;

        //记录开始轨迹开始和结束id
        public int StartImageIndex = 0;
        public int EndImageIndex = 0;

        // 是否使用角度优化
        public bool isUseAngleOpt = true;
        // 放大处理倍数
        public int scaleSize = 5;

        // 矫正缩放系数
        public double correctionScaleSizeX = 1;
        public double correctionScaleSizeY = 1;
        // 是否共享矫正系数
        public bool isCoefficientSharing = true;

        // 胶长检测
        public bool glueLenthDetEnable = false;
        public double glueWidthThre = 0;
        public double glueLenthMin = 0;
        public double glueLenthMax = 99999;
        public int glueStartID = 0;
        public int glueEndID = 99999;

        // 同一相机、同一检测段连续 NG 达到此图片数后，段结果和总结果才置为 NG。
        public int consecutiveNGCount = 5;

        



        /// <summary>补齐或修正检测段配置中的连续 NG 次数、相机启用列表和胶向中心点数量。</summary>
        /// <remarks>在加载旧配方后、开始读取检测参数前调用。直接修改当前配置对象中的缺省或无效值。</remarks>
        public void AfterDeserialize()
        {
            if (consecutiveNGCount < 1)
            {
                consecutiveNGCount = 5;
            }
            if (LaserSectionCenterPointCount < 2)
            {
                LaserSectionCenterPointCount = 5;
            }
            // 如果 JSON 里没有这个字段（旧存档），给默认值
            if (CamEnabled == null || CamEnabled.Count == 0)
            {
                CamEnabled = Enumerable.Repeat(true, CamCount).ToList();
            }
        }


        /// <summary>
        /// 各相机-图片参数
        /// </summary>
        public List<List<ImageSet>> imageSet = new List<List<ImageSet>>();
        public CutSet(string name)
        {
            this.Name = name;
        }
        CutSet() { }
        /// <summary>复制检测段及逐位置参数和起点基准，供后台检测独立读取。</summary>
        /// <returns>检测参数及起点数组均独立的副本；其余既有成员保留原有复制约定。</returns>
        /// <remarks>调用期间原配置不得被其他线程修改。</remarks>
        public CutSet Clone()
        {
            CutSet clone = (CutSet)this.MemberwiseClone();
            clone.ImageStartReferences = ImageStartReferences == null ? new ImageStartReference[4]
                : ImageStartReferences.Select(reference => reference?.Clone()).ToArray();
            clone.imageSet = new List<List<ImageSet>>();
            for (int i = 0; i < imageSet.Count; i++)
            {
                clone.imageSet.Add(new List<ImageSet>());
                for (int j = 0; j < imageSet[i].Count; j++)
                {
                    clone.imageSet[i].Add(imageSet[i][j].Clone());
                }
            }
            return clone;
        }
    }

    /// <summary>保存本帧拟合基准线、失败原因及候选点分类，为检测和设置界面提供一致的物理坐标快照。</summary>
    /// <remarks>
    /// 有效结果的 Vx、Vy 为单位方向，X、Y 为线上一点；点分类按实际拟合坐标中的直线及阈值确定，原图框用像素，旧轮廓框用矫正前轮廓单位。
    /// InlierPoints 与 RejectedPoints 只包含基准框实际取到的有限点，与直线使用同一坐标系；变换后沿用原有分类。
    /// 结果不存入车型参数、不持有 Mat；构造完成后按只读对象使用，内部点数组禁止修改，可供同帧检测结果副本共享。
    /// </remarks>
    public sealed class BaseLineResult
    {
        /// <summary>本帧直线是否有效；无效时不得使用方向及锚点参与检测或绘制。</summary>
        public bool IsValid { get; private set; }
        /// <summary>提取、拟合或坐标变换失败的原因；有效结果通常为空。</summary>
        public string Error { get; private set; }
        /// <summary>单位方向向量的 X 分量，与 Vy 配合表示无限直线。</summary>
        public double Vx { get; private set; }
        /// <summary>单位方向向量的 Y 分量，与 Vx 使用同一轮廓坐标系。</summary>
        public double Vy { get; private set; }
        /// <summary>直线上一点的 X 坐标，单位与当前检测轮廓一致。</summary>
        public double X { get; private set; }
        /// <summary>直线上一点的 Y 坐标，单位与当前检测轮廓一致。</summary>
        public double Y { get; private set; }
        /// <summary>最终直线距离阈值内的候选点，仅内部构造时赋值；发布后只读，空数组表示没有记录点。</summary>
        internal OpenCvSharp.Point2d[] InlierPoints { get; set; } = Array.Empty<OpenCvSharp.Point2d>();
        /// <summary>超过最终直线距离阈值的候选点，与内点采用同一坐标系；发布后只读。</summary>
        internal OpenCvSharp.Point2d[] RejectedPoints { get; set; } = Array.Empty<OpenCvSharp.Point2d>();

        /// <summary>创建本帧无效基准线，清空几何参数和分类点，避免沿用上一帧结果。</summary>
        /// <param name="error">失败原因，供检测日志使用；允许为空。</param>
        /// <returns>IsValid 为 false 的独立结果，无需释放资源。</returns>
        public static BaseLineResult Failure(string error)
        {
            return new BaseLineResult { Error = error };
        }

        /// <summary>校验并归一化拟合方向，创建尚未附加分类点的有效基准线。</summary>
        /// <param name="vx">方向向量的 X 分量，与 vy 共同确定方向，模长须为不小于 1e-12 的有限值。</param>
        /// <param name="vy">方向向量的 Y 分量，不要求输入已归一化。</param>
        /// <param name="x">直线上一点的有限 X 坐标，单位与检测轮廓一致。</param>
        /// <param name="y">直线上一点的有限 Y 坐标，单位与检测轮廓一致。</param>
        /// <returns>有效时返回单位方向及原锚点；方向或坐标无效时返回带原因的失败结果。</returns>
        /// <remarks>不访问共享状态，不持有非托管资源；分类点由本帧拟合流程另外附加。</remarks>
        public static BaseLineResult Create(double vx, double vy, double x, double y)
        {
            double length = Math.Sqrt(vx * vx + vy * vy);
            if (!SizeCorrectionMatrix.IsFinite(length) || length < 1e-12
                || !SizeCorrectionMatrix.IsFinite(x) || !SizeCorrectionMatrix.IsFinite(y))
                return Failure("基准线拟合结果无效。");
            return new BaseLineResult { IsValid = true, Vx = vx / length, Vy = vy / length, X = x, Y = y };
        }
    }

    [Serializable]
    /// <summary>一张图片的可序列化检测配置，保存轮廓提取、公差、尺寸矫正、基准线及独立涂胶 ROI。</summary>
    /// <remarks>
    /// 原裁剪范围使用归一化原图坐标；glueRoiRegion 使用示教原图的像素坐标，须与记录的宽高一致且不可旋转。
    /// 基准框通过 baseLineInImageCoordinates 区分历史轮廓坐标和原图坐标；各框由本实例独占，复制时应调用 Clone。
    /// 配置可变，UI 编辑和后台检测不可并发修改同一实例；不持有需释放的图像资源。
    /// </remarks>
    public class ImageSet
    {
        public int Index;
        //图像启用情况
        public bool 轮廓检测 = false;
        public double minThreshold = 40;
        public int laserMinWidth = 2;
        public bool 单帧检测 = false;
        public bool _3DGlueDet = false;
        // 原有黄色范围继续参与检测判断。
        public double widthMin = 2, widthMax = 4;
        public double leftGlueWidthMin = 1, leftGlueWidthMax = 2;
        public double rightGlueWidthMin = 1, rightGlueWidthMax = 2;
        public double heightMin = 2, heightMax = 4;
        public double areaMin = 4, areaMax = 16;
        // 绿色范围仅供设置和保存，不参与检测判断；旧配置未设置时沿用对应黄色范围。
        public double? greenWidthMin, greenWidthMax;
        public double? greenLeftGlueWidthMin, greenLeftGlueWidthMax;
        public double? greenRightGlueWidthMin, greenRightGlueWidthMax;
        public double? greenHeightMin, greenHeightMax;
        public double? greenAreaMin, greenAreaMax;
        public bool 启用裁剪 = false;
        public double LeftX = 0.25, TopY = 0.25, RightX = 0.75, DownY = 0.75;
        /// <summary>是否在轮廓提取后独立限制涂胶及气泡检测范围；旧配置默认关闭，不影响基准线。</summary>
        public bool isUseGlueRoi = false;
        /// <summary>原图像素坐标下的蓝色涂胶检测框，Angle 必须为零；未示教时为空。</summary>
        public RectData glueRoiRegion;
        /// <summary>蓝框示教时的原图宽度，单位为像素；零表示未示教。</summary>
        public int glueRoiImageWidth;
        /// <summary>蓝框示教时的原图高度，单位为像素；零表示未示教。</summary>
        public int glueRoiImageHeight;
        public bool 离散去噪 = false;
        public double 分段距离 = 1.5;
        public int 成段点数 = 3;
        public bool 拐点分段 = false;
        public double 分段弧度 = 0.070;
        public double 弧度分段距离 = 2;

        // 是否使用角度优化
        public bool isUseAngleOpt = true;

        // 历史 X/Y 系数：旧 XML 没有 sizeCorrectionMatrix 时按对角矩阵使用。
        public double correctionScaleSizeX = 1;
        public double correctionScaleSizeY = 1;

        public SizeCorrectionMatrix sizeCorrectionMatrix;

        public SizeCorrectionMatrix GetSizeCorrectionMatrix()
        {
            return sizeCorrectionMatrix ?? SizeCorrectionMatrix.FromLegacyScale(correctionScaleSizeX, correctionScaleSizeY);
        }

        // 是否使用基线
        public bool isUseBaseLine = false;
        // 每张图片独立启用、选择半侧；需同时启用基准面检测。1 为左侧，2 为右侧。
        public bool isUseHalfGlueWidth = false;
        public int glueWidthSide = 1;
        public double distBaseLineThre = 0.5;
        // 基准面距离屏蔽区间，单位为 mm；旧配置未包含这两个参数时默认均为 0。
        public double distBaseLineRangeLower = 0;
        public double distBaseLineRangeUpper = 0;

        // 是否启用气泡检测
        public bool isUseBubbleDet = false;
        // 气泡检测允许的最大点间隔；界面参数单位为 mm，计算时换算到轨迹坐标单位。
        public double bubblePointMinDistance = 5;
        public RectData baseLineRegion1 = new RectData();
        public RectData baseLineRegion2 = new RectData();
        // 旧 XML 默认为轮廓坐标；原图示教后明确标记，禁止混用两种坐标。
        public bool baseLineInImageCoordinates = false;
        public int baseLineImageWidth = 0;
        public int baseLineImageHeight = 0;

        public ImageSet(int index)
        {
            this.Index = index;
        }
        ImageSet() { }
        /// <summary>复制当前图片参数，并独立复制尺寸矩阵、基准框和涂胶框，供参数复制及移动使用。</summary>
        /// <returns>不共享可变框对象和尺寸矩阵的新参数；修改副本不会改变源参数。</returns>
        /// <remarks>不分配非托管资源；调用时源参数不得被其他线程同时修改。</remarks>
        public ImageSet Clone()
        {
            var clone = (ImageSet)MemberwiseClone();
            clone.sizeCorrectionMatrix = sizeCorrectionMatrix?.Clone();
            clone.baseLineRegion1 = Vision.CloneBaseLineRegion(baseLineRegion1);
            clone.baseLineRegion2 = Vision.CloneBaseLineRegion(baseLineRegion2);
            clone.glueRoiRegion = Vision.CloneBaseLineRegion(glueRoiRegion);
            return clone;
        }
    }

    [Serializable]
    public class XLDData
    {
        public string Name;
        //public int step = 5, halfLength = 30, halfWidth = 3, threshold = 100;
        public double[] ControlRows, ControlCols, Knots;
        public double[] Rows, Cols, Tangents;

        public XLDData(string name)
        {
            ControlRows = new double[0];
            ControlCols = new double[0];
            Knots = new double[0];
            Rows = new double[0];
            Cols = new double[0];
            Tangents = new double[0];
            this.Name = name;
        }
        XLDData() { }
        public XLDData Clone() { return (XLDData)this.MemberwiseClone(); }
    }

    [Serializable]
    /// <summary>一帧涂胶测量数据，包含毫米尺寸、轮廓坐标下的中心和基准线，以及气泡及独立 ROI 的诊断结果。</summary>
    /// <remarks>
    /// 由检测过程按帧创建，尺寸默认负值表示未检出；glueRoiError 非空时该帧必须判 NG。
    /// baseLineFit 是仅用于本帧显示的只读快照，不参与序列化；对象可变，不持有非托管资源，不得并发修改。
    /// </remarks>
    public class Data
    {
        public double row = -1, column = -1;
        public double glueHeight = -1;
        public double glueWidth = -1;
        public double glueArea = -1;
        /// <summary>独立涂胶 ROI 的配置或点集错误；空值表示未发生此类错误，供日志和结果画面提示。</summary>
        public string glueRoiError;
        // 与最终 glueWidth 对应的矩形方向，单位为弧度；无有效检测时禁止用于矫正。
        public double glueWidthAngle = double.NaN;
        // 本次结果的胶宽检测方式：0 整胶，1 左侧，2 右侧。
        public int glueWidthSide = 0;

        // 基准线拟合参数：方向向量 (item0, item1) 和线上一点 (item2, item3)。
        public double item0;
        public double item1;
        public double item2;
        public double item3;

        /// <summary>本帧基准线及分类点的只读显示快照；未启用或拟合失败时为空，不写入结果文件。</summary>
        [NonSerialized]
        [JsonIgnore]
        internal BaseLineResult baseLineFit;

        // 气泡检测结果、实际最大点间隔和检测阈值。
        public bool bubbleResult = true;
        public double bubblePointDistance = 0;
        public double bubblePointDistanceThreshold = 0;
        // 气泡超限间隔对应的两个点坐标。
        public bool bubbleGapPointValid = false;
        public double bubbleGapStartX = 0;
        public double bubbleGapStartY = 0;
        public double bubbleGapEndX = 0;
        public double bubbleGapEndY = 0;

        // 深复制
        /// <summary>按值复制本帧测量及诊断数据，并共享已构造完成的只读基准拟合点快照，供显示及复检使用。</summary>
        /// <returns>与当前帧值相同的新结果；共享字符串和只读拟合快照，无需额外资源释放。</returns>
        /// <remarks>调用期间源结果不得被其他线程修改；副本和源对象均不得修改拟合快照的内部点数组。</remarks>
        public Data Clone()
        {
            return new Data 
            { 
                row = this.row,
                column = this.column,
                glueHeight = this.glueHeight,
                glueWidth = this.glueWidth,
                glueArea = this.glueArea,
                glueRoiError = this.glueRoiError,
                glueWidthAngle = this.glueWidthAngle,
                glueWidthSide = this.glueWidthSide,
                item0 = this.item0,
                item1 = this.item1,
                item2 = this.item2,
                item3 = this.item3,
                baseLineFit = this.baseLineFit,
                bubbleResult = this.bubbleResult,
                bubblePointDistance = this.bubblePointDistance,
                bubblePointDistanceThreshold = this.bubblePointDistanceThreshold,
                bubbleGapPointValid = this.bubbleGapPointValid,
                bubbleGapStartX = this.bubbleGapStartX,
                bubbleGapStartY = this.bubbleGapStartY,
                bubbleGapEndX = this.bubbleGapEndX,
                bubbleGapEndY = this.bubbleGapEndY,
            };
        }
    }
    [Serializable]
    public class BResult
    {
        public bool glueHeight ;
        public bool glueWidth ;
        public bool glueArea ;

        // 气泡检测结果
        public bool bubbleResult = true;

      
        /// <summary>
        /// 总结果
        /// </summary>
        public bool Result = true;

        public BResult Clone()
        {
            return new BResult
            {
                glueHeight = this.glueHeight,
                glueWidth = this.glueWidth,
                glueArea = this.glueArea,
                bubbleResult = this.bubbleResult,
                
                Result = this.Result,
            };
        }
    }
}

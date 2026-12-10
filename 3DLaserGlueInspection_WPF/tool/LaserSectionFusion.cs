using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Media3D;
using OpenCvSharp;
using Wpf_Replace_halcon;

namespace _3DLaserGlueInspection
{
    /// <summary>
    /// 以 Cam1 时间序列定义一个涂胶截面，按有向夹角选相机。在线与设置预览共用同一套配帧、投影及检测逻辑。
    /// 每路原图和配方均由调用方持有；本类只在计算期间借用，输出 Mat 由调用方负责释放或移交。
    /// </summary>
    internal static class LaserSectionFusion
    {
        /// <summary>计算时间配帧容差时参考的 Cam1 采图周期数，独立于配方的胶向中心点数。</summary>
        private const int MatchingHistoryCount = 5;

        /// <summary>标识因输入暂不可用而跳过的融合帧。保留文字供离线调参查看，在线批次按帧静默跳过。</summary>
        private sealed class UnavailableFrameException : InvalidOperationException
        {
            /// <summary>保留当前帧无法继续检测的具体原因，供融合计算在返回结果时归类。</summary>
            /// <param name="message">缺帧、缺位姿、中心点不足或相邻位移不足的中文原因。</param>
            internal UnavailableFrameException(string message) : base(message) { }
        }

        /// <summary>
        /// 定义截面计算的用途。各模式共用配帧、主相机选择及单双路的阈值判断。
        /// 正式检测和预览应用已保存的尺寸矩阵；矫正模式输出未缩放的截面供同一次试算复用。
        /// </summary>
        internal enum EvaluationMode
        {
            /// <summary>默认模式，按阈值选择单路或双路，并完成涂胶判定。</summary>
            Inspection,
            /// <summary>输出原始投影截面和基准线供候选矩阵试算，按正式检测规则确定参与相机。</summary>
            Calibration,
            /// <summary>输出所选相机投影后的截面和可用的基准线，供设置界面绘制。</summary>
            Preview,
            /// <summary>按正式检测的阈值规则选出参与相机并返回，避免读取原图和提取激光。</summary>
            PreviewSelection
        }

        /// <summary>
        /// 保存同一个 Cam1 参数位置的相机选择、跳过原因和检测结果。不持有原图或 Mat；
        /// 结果在单个检测线程内构造，发布后只读。
        /// </summary>
        internal sealed class Result
        {
            /// <summary>按 Cam1～4 索引排列的实际图片 ID，-1 表示没有有效时间匹配。</summary>
            internal readonly int[] ImageIds = { -1, -1, -1, -1 };
            /// <summary>主相机索引，从零开始；-1 表示尚无可靠选择。</summary>
            internal int Main = -1;
            /// <summary>辅助融合相机索引，从零开始；-1 表示未选出邻机。</summary>
            internal int Neighbor = -1;
            /// <summary>配方指定的基准线相机索引；-1 表示无指定。</summary>
            internal int ConfiguredBaseLine = -1;
            /// <summary>本帧实际尝试取基准线的相机索引；-1 表示未尝试。</summary>
            internal int BaseLineCamera = -1;
            /// <summary>本帧主相机在中心 XY 平面内的原始夹角，单位为度。</summary>
            internal double Angle;
            /// <summary>各相机原始投影夹角，单位为度，范围为 0～180。投影无效或缺少标定时为空。</summary>
            internal readonly double?[] CameraAngles = new double?[4];
            /// <summary>跳过本帧或预览缺少有效基准线的中文原因；正式检测完成后使用 Verdict。</summary>
            internal string SkipReason;
            /// <summary>输入暂不可用时为 true，在线流程保留跳帧状态并省略该帧的日志。</summary>
            internal bool SkipWithoutLog;
            /// <summary>当前位置是否实际执行了单路或融合宽高检测。</summary>
            internal bool Inspected;
            /// <summary>是否构建出有效涂胶区域。</summary>
            internal bool HasGlue;
            /// <summary>现有检测器产生的判定和各项状态，只在 Inspected 为 true 时有效。</summary>
            internal BResult Verdict;
            /// <summary>检测尺寸以及与截面轮廓同坐标的基准线；构造完成后只读。</summary>
            internal Data Data;
            /// <summary>与返回轮廓同坐标的基准线，矫正试算模式下为未缩放的投影；未配置时为空。</summary>
            internal BaseLineResult SectionLine;
            /// <summary>完整截面中由两路数据共同计算的配对点数，仅在双路融合后有效。</summary>
            internal int BlendedCount;
            /// <summary>用于显示忽略高度和屏蔽区间的实际检测参数，按只读使用。</summary>
            internal ImageSet PlotSettings;
            /// <summary>需刷新在线三维视图时输出的截面点，单位为米；其他帧为空。</summary>
            internal Point3D[] DisplayPoints;
        }

        /// <summary>计算融合投影画布额外叠加的像素偏移，供设置页和运行结果采用相同的坐标显示。</summary>
        /// <param name="cut">本帧所属检测段，偏移以毫米配置、按放大倍数换算为像素。</param>
        /// <param name="projected">轮廓采用运动横截面坐标时为 true，沿用相机原有轮廓坐标时为 false。</param>
        /// <returns>绘图函数会叠加公共偏移，本返回值只描述融合截面的附加水平、垂直像素偏移。</returns>
        internal static (double X, double Y) GetSectionDisplayOffset(CutSet cut, bool projected)
        {
            return projected ? (cut.ShowOffsetX * (double)cut.scaleSize, cut.ShowOffsetY * (double)cut.scaleSize) : (0, 0);
        }

        /// <summary>取得指定相机在同一参数位置的检测配置。</summary>
        /// <param name="cut">检测段配置，不允许为空。</param>
        /// <param name="camera">从零开始的相机索引。</param>
        /// <param name="parameterId">由 Cam1 起点对齐得到的参数位置。</param>
        /// <returns>借用的配置；索引越界或缺配置时为空。</returns>
        internal static ImageSet GetSettings(CutSet cut, int camera, int parameterId)
        {
            return camera >= 0 && camera < cut.imageSet.Count && parameterId >= 0
                && parameterId < cut.imageSet[camera].Count ? cut.imageSet[camera][parameterId] : null;
        }

        /// <summary>把指定参数位置的基准线交给最后启用的相机，保留所有已示教区域。</summary>
        /// <param name="cut">要写回参数的检测段，只能在设置线程持有时调用。</param>
        /// <param name="parameterId">从零开始的共同位置。</param>
        /// <param name="camera">刚启用基准线的相机索引，从零开始。</param>
        internal static void SelectBaseLine(CutSet cut, int parameterId, int camera)
        {
            for (int index = 0; index < cut.imageSet.Count; index++)
            {
                ImageSet settings = GetSettings(cut, index, parameterId);
                if (settings != null && index != camera) settings.isUseBaseLine = false;
            }
        }

        /// <summary>按时间键做双向最近邻配帧，同一辅助帧只给一个位置使用。最大时间差为 Cam1 近期帧周期的一半。</summary>
        /// <param name="reference">按时间递增的 Cam1 帧键；在线调用需等待下一帧或本段采集关闭。</param>
        /// <param name="referenceId">本段 Cam1 的实际图片 ID。</param>
        /// <param name="cameraKeys">当前待匹配相机的帧键，可为空或为空集合。</param>
        /// <returns>最近且未超出允许时间差的实际 ID；时间差相同优先取较早帧，失败返回 -1。</returns>
        internal static int MatchImage(IList<long> reference, int referenceId, IList<long> cameraKeys)
        {
            if (reference == null || referenceId < 0 || referenceId >= reference.Count
                || cameraKeys == null || cameraKeys.Count == 0) return -1;
            long target = reference[referenceId];
            int low = 0, high = cameraKeys.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (cameraKeys[middle] < target) low = middle + 1;
                else high = middle;
            }
            int latest = cameraKeys.Count - 1;
            int best = Math.Min(low, latest);
            if (low > 0 && target - cameraKeys[low - 1] <= Math.Abs(cameraKeys[best] - target))
                best = low - 1;
            if (cameraKeys[best] == target) return best;
            double difference = Math.Abs((double)cameraKeys[best] - target);
            if ((referenceId > 0 && Math.Abs((double)cameraKeys[best] - reference[referenceId - 1]) <= difference)
                || (referenceId + 1 < reference.Count && Math.Abs((double)cameraKeys[best] - reference[referenceId + 1]) < difference))
                return -1;

            int first = Math.Max(0, referenceId - MatchingHistoryCount);
            int last = referenceId == 0 ? Math.Min(1, reference.Count - 1) : referenceId;
            if (last <= first) return -1;
            var periods = new List<long>(last - first);
            for (int i = first + 1; i <= last; i++)
                if (reference[i] > reference[i - 1]) periods.Add(reference[i] - reference[i - 1]);
            periods.Sort();
            return periods.Count > 0 && difference <= periods[(periods.Count - 1) / 2] / 2.0
                ? best : -1;
        }

        /// <summary>在已排序的共同时钟序列中插值位姿，在线和回放都要求时间键受到有效位姿包围。</summary>
        /// <param name="keys">递增采样时间键；发布键前必须先发布对应位姿。</param>
        /// <param name="poses">与 keys 逐项对应的原始位姿，可在尾部追加。</param>
        /// <param name="time">图像时间键，单位与 keys 相同。</param>
        /// <returns>匹配或插值位姿；没有覆盖时为空。</returns>
        internal static PoseParameters InterpolatePose(IList<long> keys, IList<PoseParameters> poses, long time)
        {
            int low = 0, high = keys.Count - 1;
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                if (keys[middle] == time) return poses[middle];
                if (keys[middle] < time) low = middle + 1;
                else high = middle - 1;
            }
            if (high < 0 || low >= keys.Count || keys[low] <= keys[high]) return null;
            HMatrixTransform.mathHPose(poses[high], poses[low], out PoseParameters pose,
                (time - keys[high]) / (double)(keys[low] - keys[high]));
            return pose;
        }

        /// <summary>取得当前 Cam1 帧用于起点匹配和轨迹绘制的传感器中心。</summary>
        /// <param name="calibration">当前车型的标定数据，必须含 Cam1 中心和对应手眼标定。</param>
        /// <param name="group">当前车型的标定组名。</param>
        /// <param name="pose">当前帧的插值机器人位姿，平移单位为米。</param>
        /// <returns>眼在手上时为基座坐标，其他模式为法兰坐标，单位为米。</returns>
        internal static Point3D ReadCenter(CamParams calibration, string group, PoseParameters pose)
        {
            using (Mat camera = GetCam1ToOutput(calibration, group, "Cam1", calibration.CamHandEyeType[group], pose))
            using (Mat center = camera * calibration.CenterToCam1[group]["Cam1"])
                return Map(center, 0, 0);
        }

        /// <summary>
        /// 从配方指定数量的连续中心点估计胶向并选主相机。预览和检测依同一阈值及可用相机数选择单路或双路，再投影到运动横截面。
        /// 双路时并行提取两张图的激光并合并投影。按主相机配置对截面和基准线同步施加尺寸矩阵后再预览或执行判定。
        /// 矫正试算模式保留未缩放的截面，避免把已生效的矩阵重复应用到候选结果。
        /// </summary>
        /// <param name="cut">检测段快照，含各路 ROI、公差、基准线、胶向中心点数和融合阈值。</param>
        /// <param name="parameterId">经 Cam1 起点对齐的共同参数 ID。</param>
        /// <param name="referenceId">本段 Cam1 的实际图像 ID。</param>
        /// <param name="calibration">当前车型的相机组标定及相机配置，只读借用。</param>
        /// <param name="group">相机参数组名称，对应 calibration 的字典键。</param>
        /// <param name="getKeys">按相机索引借用已经排序的原始时间键序列；缺流时返回空。</param>
        /// <param name="getImage">按相机索引、时间键借用原图；缺图时返回空，调用方保证生命周期。</param>
        /// <param name="getPose">按原始时间键取得准确或插值的机器人位姿；缺测时返回空。</param>
        /// <param name="contour">输出原始检测坐标中的截面 Mat；调用方负责释放，跳过时可为空。</param>
        /// <param name="region">胶区域 Mat，正式检测时由调用方创建并负责释放，两种预览模式均可传空。</param>
        /// <param name="rectangle">胶外接矩形 Mat，正式检测时由调用方创建并负责释放，两种预览模式均可传空。</param>
        /// <param name="evaluation">选择正式检测、矫正试算、几何预览或仅选机，默认执行正式检测。</param>
        /// <param name="collectDisplayPoints">同时返回用于在线三维显示的米制点云；无需刷新时应传 false。</param>
        /// <returns>本位置的原始夹角、配帧与预览或检测状态；跳过时附原因，并标记应在在线流程静默处理的缺输入情况。</returns>
        /// <remarks>原图和参数在本方法返回前须有效且只读。基准线、投影、融合和检测由调用线程依次处理，计算失败时释放未完成的截面。</remarks>
        internal static Result Evaluate(CutSet cut, int parameterId, int referenceId, CamParams calibration, string group,
            Func<int, IList<long>> getKeys, Func<int, long, Mat> getImage, Func<long, PoseParameters> getPose,
            out Mat contour, ref Mat region, ref Mat rectangle, EvaluationMode evaluation = EvaluationMode.Inspection,
            bool collectDisplayPoints = false)
        {
            var result = new Result();
            bool inspecting = evaluation == EvaluationMode.Inspection;
            bool calibrating = evaluation == EvaluationMode.Calibration;
            contour = null;
            try
            {
                IList<long> reference = getKeys(0);
                if (reference == null || referenceId < 0 || referenceId >= reference.Count)
                    throw new InvalidOperationException("缺少对应的 Cam1 图片。");
                long referenceKey = reference[referenceId];
                result.ImageIds[0] = referenceId;
                for (int camera = 1; camera < result.ImageIds.Length; camera++)
                    result.ImageIds[camera] = MatchImage(reference, referenceId, getKeys(camera));

                int pointCount = cut.LaserSectionCenterPointCount;
                if (pointCount < 2) throw new InvalidOperationException("融合方向中心点数至少为 2。");
                if (referenceId + 1 < pointCount)
                    throw new UnavailableFrameException($"计算胶向需要 {pointCount} 个 Cam1 中心点，当前只有 {referenceId + 1} 个。");
                CameraHandEyeType mode = calibration.CamHandEyeType[group];
                Mat centerToCam1 = calibration.CenterToCam1[group]["Cam1"];
                using (Mat anchorToOutput = GetCam1ToOutput(calibration, group, "Cam1", mode, getPose(referenceKey)))
                using (Mat center = anchorToOutput * centerToCam1)
                {
                    Point3D origin = Map(center, 0, 0);
                    var history = new Point3D[pointCount];
                    history[pointCount - 1] = origin;
                    for (int i = 0; i < pointCount - 1; i++)
                    {
                        using (Mat earlier = GetCam1ToOutput(calibration, group, "Cam1", mode,
                            getPose(reference[referenceId - pointCount + 1 + i])))
                            history[i] = Map(earlier, centerToCam1.At<double>(0, 3),
                                centerToCam1.At<double>(1, 3), centerToCam1.At<double>(2, 3));
                    }
                    Vector3D normal = FitDirection(history);
                    Vector3D centerX = Axis(center, 0), centerY = Axis(center, 1);
                    double moveX = Vector3D.DotProduct(normal, centerX), moveY = Vector3D.DotProduct(normal, centerY);
                    if (!(moveX * moveX + moveY * moveY >= 1e-12))
                        throw new InvalidOperationException("胶向在传感器中心 XY 平面的投影无效。");
                    double moveBearing = Math.Atan2(moveY, moveX);
                    double?[] angles = result.CameraAngles;
                    var eligible = new bool[angles.Length];
                    bool anyGlueDetection = false;
                    using (Mat cam1ToCenter = centerToCam1.Inv())
                    {
                        for (int camera = 0; camera < angles.Length; camera++)
                        {
                            string key = "Cam" + (camera + 1);
                            ImageSet frame = GetSettings(cut, camera, parameterId);
                            if (frame?.isUseBaseLine == true && result.ConfiguredBaseLine < 0)
                                result.ConfiguredBaseLine = camera;
                            if (!calibration.CamToCam1[group].TryGetValue(key, out Mat camToCam1)) continue;
                            using (Mat camToCenter = cam1ToCenter * camToCam1)
                            {
                                Vector3D axis = Axis(camToCenter, 2);
                                if (!(axis.X * axis.X + axis.Y * axis.Y >= 1e-12)) continue;
                                double bearing = Math.Atan2(axis.Y, axis.X);
                                angles[camera] = Math.Abs(SignedAngle(bearing - moveBearing)) * 180 / Math.PI;
                            }
                            eligible[camera] = calibration.Param[group].TryGetValue(key, out var hardware) && hardware.Enable
                                && camera < cut.CamEnabled.Count && cut.CamEnabled[camera] && frame?.轮廓检测 == true;
                            if (eligible[camera])
                            {
                                // 辅助相机只需要配置激光轮廓。任何参与相机启用三维检测，即可按原始夹角确定本位置的主相机。
                                anyGlueDetection |= frame._3DGlueDet;
                            }
                        }
                    }

                    if ((inspecting || calibrating) && !anyGlueDetection) throw new InvalidOperationException("该位置未启用三维涂胶检测。");
                    int[] ordered = Enumerable.Range(0, angles.Length).Where(camera => eligible[camera])
                        .OrderBy(camera => angles[camera]).ToArray();
                    if (ordered.Length == 0) throw new InvalidOperationException("该位置没有启用轮廓检测的有效相机。");
                    result.Main = ordered[0];
                    result.Angle = angles[result.Main].Value;
                    string mainKey = "Cam" + (result.Main + 1);
                    ImageSet main = GetSettings(cut, result.Main, parameterId);
                    result.PlotSettings = main;
                    double limit = cut.LaserSectionFusionAngle;
                    if (!SizeCorrectionMatrix.IsFinite(limit) || limit < 0 || limit > 180)
                        throw new InvalidOperationException("融合角度阈值必须在 0～180 度内。");
                    if (cut.scaleSize <= 0)
                        throw new InvalidOperationException("截面的处理放大倍数必须大于零。");

                    bool useDual = ordered.Length > 1 && result.Angle > limit;
                    if (useDual)
                    {
                        result.Neighbor = FindNeighbor(ordered);
                        if (result.Neighbor < 0) throw new InvalidOperationException("主相机没有可参与融合的相邻相机。");
                        result.BaseLineCamera = result.ConfiguredBaseLine == result.Neighbor ? result.Neighbor : result.Main;
                    }
                    else if (main.isUseBaseLine)
                        result.BaseLineCamera = result.Main;
                    if (evaluation == EvaluationMode.PreviewSelection) return result;

                    // 截面竖轴尽量朝向公共坐标系 +Z。WPF 检测坐标向下为正，因此投影时反转竖轴。
                    var up = Math.Abs(normal.Z) < 0.95 ? new Vector3D(0, 0, 1) : new Vector3D(0, 1, 0);
                    Vector3D u = Vector3D.CrossProduct(up, normal);
                    u.Normalize();
                    Vector3D v = Vector3D.CrossProduct(normal, u);
                    var projected = new (Point2d Point, double Column)[useDual ? 2 : 1][];
                    BaseLineResult baseLine = null;
                    Mat mainSource = ReadImage(result, result.Main, getKeys, getImage, out long mainKeyTime);
                    var mainInput = (Camera: result.Main, Key: mainKey, Image: mainSource, Time: mainKeyTime,
                        Frame: main, Hardware: calibration.Param[group][mainKey]);
                    var neighborInput = default((int Camera, string Key, Mat Image, long Time, ImageSet Frame, CamParam Hardware));
                    (Mat Main, Mat Neighbor, Mat BaseLine) extracted;
                    if (useDual)
                    {
                        string neighborKey = "Cam" + (result.Neighbor + 1);
                        Mat neighborSource = ReadImage(result, result.Neighbor, getKeys, getImage, out long neighborKeyTime);
                        neighborInput = (result.Neighbor, neighborKey, neighborSource, neighborKeyTime,
                            GetSettings(cut, result.Neighbor, parameterId), calibration.Param[group][neighborKey]);
                        extracted = ExtractPair(
                            (mainInput.Image, mainInput.Frame, mainInput.Hardware),
                            (neighborInput.Image, neighborInput.Frame, neighborInput.Hardware),
                            result.BaseLineCamera == result.Main);
                    }
                    else
                    {
                        Mat pixels = Vision.ExtractDetectionPixels(mainSource, mainInput.Hardware, main,
                            result.BaseLineCamera == result.Main, out Mat expanded);
                        extracted = (pixels, null, expanded);
                    }
                    using (extracted.Main)
                    using (extracted.Neighbor)
                    using (extracted.BaseLine)
                    {
                        for (int i = 0; i < projected.Length; i++)
                        {
                            var input = i == 0 ? mainInput : neighborInput;
                            int camera = input.Camera;
                            string key = input.Key;
                            Mat image = input.Image;
                            ImageSet frame = input.Frame;
                            CamParam hardware = input.Hardware;
                            Mat pixels = i == 0 ? extracted.Main : extracted.Neighbor;
                            var intrinsic = calibration.CamPar[group][key];
                            PoseParameters light = calibration.LightInCam[group][key];
                            using (Mat camera1 = GetCam1ToOutput(calibration, group, key, mode, getPose(input.Time)))
                            using (Mat transform = camera1 * calibration.CamToCam1[group][key] * calibration.LightToCam[group][key])
                            {
                                ImageGlueRoiSelection roi = ImageGlueRoiSelection.Create(pixels, hardware, frame, image.Cols, image.Rows);
                                if (inspecting && !useDual && (pixels.Empty() || roi?.Error != null))
                                {
                                    result.Inspected = true;
                                    result.Verdict = new BResult { Result = false };
                                    result.Data = new Data { glueRoiError = roi?.Error, glueWidthSide = Vision.GetGlueWidthSide(main) };
                                    return result;
                                }
                                if (roi?.Error != null) throw new InvalidOperationException(key + " " + roi.Error);
                                using (Mat selected = roi?.Select(pixels))
                                {
                                    Mat samples = selected ?? pixels;
                                    Vision.GetXY(intrinsic, light, samples, out Mat measured);
                                    using (measured)
                                    {
                                        if (measured.Cols != 2 || measured.Rows != samples.Rows || measured.Rows < 2)
                                            throw new InvalidOperationException(key + " 涂胶区域内的有效激光点不足。");
                                        projected[i] = new (Point2d, double)[measured.Rows];
                                        for (int j = 0; j < measured.Rows; j++)
                                            projected[i][j] = (Project(Map(transform, measured.At<double>(j, 0), measured.At<double>(j, 1)),
                                                origin, u, v, cut), samples.At<double>(j, 0));
                                    }
                                }
                                if (camera == result.BaseLineCamera)
                                {
                                    double angleScale = frame.isUseAngleOpt ? Vision.GetRobotAndCamAngleScale(
                                        Math.Min(angles[camera].Value, 180 - angles[camera].Value)) : 1;
                                    BaseLineResult lightLine = Vision.PrepareSectionBaseLine(image, hardware, intrinsic, light,
                                        frame, cut, pixels, extracted.BaseLine, angleScale);
                                    if (!lightLine.IsValid)
                                    {
                                        if (useDual) throw new InvalidOperationException(key + " " + lightLine.Error);
                                        baseLine = lightLine;
                                        continue;
                                    }
                                    Point2d start = Project(Map(transform, lightLine.X, lightLine.Y), origin, u, v, cut);
                                    Point2d end = Project(Map(transform, lightLine.X + lightLine.Vx * 0.001,
                                        lightLine.Y + lightLine.Vy * 0.001), origin, u, v, cut);
                                    baseLine = BaseLineResult.Create(end.X - start.X, end.Y - start.Y, start.X, start.Y);
                                    if (!baseLine.IsValid && useDual) throw new InvalidOperationException(key + " 基准线投影退化。");
                                    if (baseLine.IsValid && (inspecting || calibrating))
                                    {
                                        // 正式结果需要按原拟合分类显示，分类点与基准线使用相同的截面投影。
                                        baseLine.InlierPoints = lightLine.InlierPoints
                                            .Select(p => Project(Map(transform, p.X, p.Y), origin, u, v, cut)).ToArray();
                                        baseLine.RejectedPoints = lightLine.RejectedPoints
                                            .Select(p => Project(Map(transform, p.X, p.Y), origin, u, v, cut)).ToArray();
                                    }
                                }
                            }
                        }
                    }
                    // 预览和正式融合使用同一基准线相机作为采样参考，两路的未配对有效点共同补全截面。
                    int sampleReference = result.BaseLineCamera == result.Main ? 0 : 1;
                    Point2d[] section = useDual
                        ? Merge(projected[sampleReference], projected[1 - sampleReference], baseLine, out result.BlendedCount)
                        : projected[0].Select(sample => sample.Point).ToArray();
                    if (section.Length < 2) throw new InvalidOperationException("横截面没有足够的有效激光点。");
                    contour = new Mat(section.Length, 2, MatType.CV_64FC1);
                    for (int i = 0; i < section.Length; i++)
                    {
                        contour.At<double>(i, 0) = section[i].X;
                        contour.At<double>(i, 1) = section[i].Y;
                    }
                    ImageSet baselineSettings = GetSettings(cut, result.BaseLineCamera, parameterId);
                    if (!calibrating)
                    {
                        // 原图 ROI 与双路匹配已经完成，矩阵只作用于最终截面及同坐标系的基准线。
                        SizeCorrectionMatrix correction = main.GetSizeCorrectionMatrix();
                        Vision.ApplySizeCorrectionMatrix(contour, correction);
                        baseLine = Vision.TransformBaseLine(baseLine, correction);
                    }
                    result.SectionLine = baseLine;
                    if (evaluation == EvaluationMode.Preview)
                    {
                        result.PlotSettings = baselineSettings ?? main;
                        if (baseLine?.IsValid == false) result.SkipReason = baseLine.Error;
                        return result;
                    }
                    if (collectDisplayPoints)
                    {
                        // 将已矫正的截面点逆转画布偏移与毫米缩放，在线三维显示也采用矫正几何。
                        result.DisplayPoints = new Point3D[contour.Rows];
                        for (int i = 0; i < contour.Rows; i++)
                            result.DisplayPoints[i] = origin
                                + u * ((contour.At<double>(i, 0) / cut.scaleSize - cut.ShowWidth / 2.0) / 1000)
                                + v * ((cut.ShowHeight / 2.0 - contour.At<double>(i, 1) / cut.scaleSize) / 1000);
                    }
                    ImageSet detection = main.Clone();
                    detection.isUseBaseLine = detection.baseLineInImageCoordinates = baselineSettings != null;
                    detection.isUseGlueRoi = false;
                    if (baselineSettings != null)
                    {
                        detection.distBaseLineThre = baselineSettings.distBaseLineThre;
                        detection.distBaseLineRangeLower = baselineSettings.distBaseLineRangeLower;
                        detection.distBaseLineRangeUpper = baselineSettings.distBaseLineRangeUpper;
                    }
                    result.PlotSettings = detection;
                    if (inspecting) Detect(contour, cut, detection, baseLine, result, ref region, ref rectangle);
                    return result;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is OpenCVException || ex is KeyNotFoundException)
            {
                contour?.Dispose();
                contour = null;
                result.SkipReason = ex.Message;
                result.SkipWithoutLog = ex is UnavailableFrameException;
                return result;
            }
        }

        /// <summary>从同一时间段取出已匹配的原图，缺图时指出具体相机。</summary>
        /// <param name="result">含各相机实际图片 ID 的本帧状态。</param>
        /// <param name="camera">从零开始的相机索引。</param>
        /// <param name="keys">按相机索引读取已发布的原始时间键。</param>
        /// <param name="images">按相机索引和时间键借用原图。</param>
        /// <param name="time">输出匹配图像的时间键。</param>
        /// <returns>当前帧借用的 Mat，调用方不得释放。</returns>
        /// <exception cref="InvalidOperationException">匹配到的原图无效；正常缺少匹配帧时使用可静默跳过的子类型。</exception>
        private static Mat ReadImage(Result result, int camera, Func<int, IList<long>> keys, Func<int, long, Mat> images, out long time)
        {
            if (result.ImageIds[camera] < 0) throw new UnavailableFrameException($"Cam{camera + 1} 缺少时间相符的图像。");
            time = keys(camera)[result.ImageIds[camera]];
            Mat image = images(camera, time);
            if (image == null || image.Empty()) throw new InvalidOperationException($"Cam{camera + 1} 的匹配原图为空。");
            return image;
        }

        /// <summary>
        /// 同时提取当前融合截面的两路激光点。两路裁剪及输出各自独立，完成屏障保证原图在返回或抛出异常前不再被提取任务访问。
        /// </summary>
        /// <param name="main">主相机的完整原图、逐帧裁剪参数和相机偏移配置，调用期间须有效且只读。</param>
        /// <param name="neighbor">邻机的完整原图、逐帧裁剪参数和相机偏移配置，调用期间须有效且只读。</param>
        /// <param name="mainProvidesBaseLine">为 true 时主相机使用联合提取，否则由邻机提供基准线取点。</param>
        /// <returns>两路的红框轮廓和可为空的基准线相机扩展点，均含各自相机偏移，由调用方释放。</returns>
        /// <exception cref="InvalidOperationException">一路或两路裁剪或提取失败，保留底层异常以供本帧跳过逻辑处理。</exception>
        /// <exception cref="AggregateException">出现非预期的并行任务异常，保留原始异常信息并向调用方传播。</exception>
        /// <remarks>只调度当前截面的两路提取。任一路失败时等待两路退出，并释放已经产生的点矩阵。</remarks>
        private static (Mat Main, Mat Neighbor, Mat BaseLine) ExtractPair(
            (Mat Image, ImageSet Frame, CamParam Camera) main, (Mat Image, ImageSet Frame, CamParam Camera) neighbor,
            bool mainProvidesBaseLine)
        {
            Mat mainPixels = null, neighborPixels = null, mainExpanded = null, neighborExpanded = null;
            bool completed = false;
            try
            {
                Parallel.Invoke(
                    () => mainPixels = Vision.ExtractDetectionPixels(main.Image, main.Camera, main.Frame, mainProvidesBaseLine, out mainExpanded),
                    () => neighborPixels = Vision.ExtractDetectionPixels(neighbor.Image, neighbor.Camera, neighbor.Frame, !mainProvidesBaseLine, out neighborExpanded));
                completed = true;
                return (mainPixels, neighborPixels, mainExpanded ?? neighborExpanded);
            }
            catch (AggregateException ex) when (ex.InnerExceptions.All(error => error is InvalidOperationException || error is OpenCVException))
            {
                string reason = string.Join("，", ex.InnerExceptions.Select(error => error.Message).Distinct());
                throw new InvalidOperationException("融合激光提取失败：" + reason, ex);
            }
            finally
            {
                if (!completed)
                {
                    mainPixels?.Dispose();
                    neighborPixels?.Dispose();
                    mainExpanded?.Dispose();
                    neighborExpanded?.Dispose();
                }
            }
        }


        /// <summary>对已按原图 ROI 筛选并投影的截面执行去噪和涂胶检测，写入本帧判定。</summary>
        /// <param name="contour">已转换到同一检测坐标的双列轮廓。</param>
        /// <param name="cut">检测段设置，提供每毫米的坐标倍数。</param>
        /// <param name="settings">用于本次检测的公差和筛选配置。</param>
        /// <param name="line">已投影到同一横截面的基准线；单路未启用基准线时可为空。</param>
        /// <param name="result">接收检测数据、是否找到胶和判定的本帧对象。</param>
        /// <param name="region">调用方提供的胶区域输出。</param>
        /// <param name="rectangle">调用方提供的胶外接矩形输出。</param>
        /// <remarks>调用方持有输入和输出矩阵，去噪产生的临时矩阵在方法内释放。</remarks>
        private static void Detect(Mat contour, CutSet cut, ImageSet settings, BaseLineResult line,
            Result result, ref Mat region, ref Mat rectangle)
        {
            Mat filtered = null;
            try
            {
                if (settings.离散去噪)
                    Vision.TrajectoryDiscreteFilter(contour, out filtered, settings.分段距离 * cut.scaleSize, settings.成段点数);
                Vision.singleFrameDetAndResult(filtered ?? contour, settings, cut, ref result.HasGlue, ref result.Data,
                    ref result.Verdict, ref region, ref rectangle, contour, baseLine: line);
                result.Inspected = true;
            }
            finally { filtered?.Dispose(); }
        }

        /// <summary>创建当前时刻从 Cam1 到统一输出坐标系的刚体矩阵。</summary>
        /// <param name="calibration">含手眼及七轴标定的相机组配置。</param>
        /// <param name="group">标定组名。</param>
        /// <param name="camera">用于选择当前这路的手眼和七轴参数。</param>
        /// <param name="mode">手眼模式。眼在手上输出到机器人基座，其余输出到随工件移动的法兰。</param>
        /// <param name="pose">该图像时刻的机器人位姿，平移单位为米，七轴模式必须包含 R7。</param>
        /// <returns>由调用方释放的 4×4 齐次矩阵。</returns>
        /// <exception cref="InvalidOperationException">位姿转换或七轴标定失败；缺少对应位姿时使用可静默跳过的子类型。</exception>
        private static Mat GetCam1ToOutput(CamParams calibration, string group, string camera, CameraHandEyeType mode, PoseParameters pose)
        {
            if (pose == null) throw new UnavailableFrameException(camera + " 图像缺少对应的机器人位姿。");
            PoseParameters transformPose = mode == CameraHandEyeType.EyeInHand ? pose : Vision.PoseInv(pose);
            using (var motion = new Mat())
            {
                if (Vision.poseToHomMat3d(transformPose.PoseType, transformPose.x, transformPose.y, transformPose.z,
                    transformPose.rx, transformPose.ry, transformPose.rz, motion.CvPtr) != 0)
                    throw new InvalidOperationException(camera + " 位姿矩阵转换失败。");
                if (mode == CameraHandEyeType.EyeInHand) return motion * calibration.Cam1ToTool[group][camera];
                if (mode != CameraHandEyeType.SevenAxis) return motion * calibration.Cam1ToBase[group][camera];
                if (!SevenAxisRobotSupport.TryPredictCam1ToBase(calibration.SevenAxisCalibration[group][camera],
                    pose.R7, out Mat predicted, out string error))
                    throw new InvalidOperationException(camera + " 七轴标定计算失败：" + error);
                using (predicted) return motion * predicted;
            }
        }

        /// <summary>拟合包含当前帧的局部中心轨迹，用采集顺序确定方向。以相邻帧实际位移区分低速移动和停顿。</summary>
        /// <param name="history">至少两个连续 Cam1 中心点，按采集时间递增，最后一个是当前帧，单位为米。</param>
        /// <returns>垂直截面的单位法向量，有向，从较早中心指向较晚中心。</returns>
        /// <exception cref="InvalidOperationException">最后一步位移小于 0.001 mm、数值无效，或局部轨迹无法给出稳定方向。</exception>
        private static Vector3D FitDirection(Point3D[] history)
        {
            // P131 停顿附近仍有亚微米插值变化。保留 1 微米的单步判定，允许实际慢速移动，
            // 并避免用固定的多帧总距离门槛限制用户可设的短窗口。
            const double minimumStep = 0.000001;
            Vector3D latest = history[history.Length - 1] - history[history.Length - 2];
            if (!SizeCorrectionMatrix.IsFinite(latest.Length) || latest.Length < minimumStep)
                throw new UnavailableFrameException("传感器相邻帧位移低于 0.001 mm，跳过当前截面。");
            Vector3D mean = new Vector3D(), axis = new Vector3D();
            for (int i = 0; i < history.Length; i++)
            {
                Vector3D offset = history[i] - history[0];
                mean += offset / history.Length;
                axis += offset * (i - (history.Length - 1) / 2.0);
            }
            if (!SizeCorrectionMatrix.IsFinite(axis.Length) || axis.Length < 1e-9)
                throw new InvalidOperationException("胶向不可用，传感器没有有效位移。");
            axis.Normalize();
            double travel = Vector3D.DotProduct(history[history.Length - 1] - history[0], axis);
            if (travel < minimumStep || Vector3D.DotProduct(latest, axis) <= 0)
                throw new InvalidOperationException("传感器局部移动方向不稳定。");
            for (int i = 0; i < history.Length; i++)
                if (Vector3D.CrossProduct(history[i] - history[0] - mean, axis).Length > 0.2 * travel
                    || (i > 0 && Vector3D.DotProduct(history[i] - history[i - 1], axis) < -0.2 * travel))
                    throw new InvalidOperationException("传感器局部移动方向不稳定。");
            return axis;
        }

        /// <summary>按 Cam4 → Cam1 → Cam2 → Cam3 → Cam4 的物理环形位置，从主相机两侧选择原始夹角最小的有效相机。</summary>
        /// <param name="camerasByAngle">有效相机的零基索引，已按原始夹角升序排列。首项为主相机，不能是空数组。</param>
        /// <returns>选中的相邻相机索引；两侧均不可用时返回 -1。</returns>
        private static int FindNeighbor(int[] camerasByAngle)
        {
            const int cameraCount = 4;
            int main = camerasByAngle[0];
            int previous = (main + cameraCount - 1) % cameraCount;
            int next = (main + 1) % cameraCount;
            return camerasByAngle.Where(camera => camera == previous || camera == next).DefaultIfEmpty(-1).First();
        }

        /// <summary>将有向方位差转换到 -π～π，保留顺、逆时针信息。</summary>
        /// <param name="radians">有向方位差，单位为弧度。</param>
        /// <returns>同方向的最短方位差，单位为弧度。</returns>
        private static double SignedAngle(double radians) => Math.Atan2(Math.Sin(radians), Math.Cos(radians));

        /// <summary>按刚体矩阵把光平面或相机局部点转到输出坐标系。</summary>
        /// <param name="transform">局部坐标到输出坐标系的 4×4 齐次矩阵。</param>
        /// <param name="x">局部 X，单位为米。</param>
        /// <param name="y">局部 Y，单位为米。</param>
        /// <param name="z">局部 Z，单位为米，光平面点为零。</param>
        /// <returns>输出坐标系下的点，单位为米。</returns>
        private static Point3D Map(Mat transform, double x, double y, double z = 0)
        {
            return new Point3D(
                transform.At<double>(0, 0) * x + transform.At<double>(0, 1) * y + transform.At<double>(0, 2) * z + transform.At<double>(0, 3),
                transform.At<double>(1, 0) * x + transform.At<double>(1, 1) * y + transform.At<double>(1, 2) * z + transform.At<double>(1, 3),
                transform.At<double>(2, 0) * x + transform.At<double>(2, 1) * y + transform.At<double>(2, 2) * z + transform.At<double>(2, 3));
        }

        /// <summary>读取坐标变换矩阵的一列，取得局部轴在输出系中的方向。</summary>
        /// <param name="transform">局部坐标到输出系的 4×4 刚体矩阵。</param>
        /// <param name="column">轴索引，0 为 X、1 为 Y、2 为 Z。</param>
        /// <returns>对应轴的方向，不包含平移。</returns>
        private static Vector3D Axis(Mat transform, int column) => new Vector3D(
            transform.At<double>(0, column), transform.At<double>(1, column), transform.At<double>(2, column));

        /// <summary>把三维点正交投影到横截面，再转换到 GB 的检测画布坐标。</summary>
        /// <param name="point">公共输出坐标系中的点，单位为米。</param>
        /// <param name="origin">Cam1 当前中心，单位为米。</param>
        /// <param name="u">截面向右的单位轴。</param>
        /// <param name="v">截面向上的单位轴。</param>
        /// <param name="cut">检测段，提供画布大小和每毫米的坐标倍数。</param>
        /// <returns>与现有检测器兼容的二维坐标，Y 轴向下。</returns>
        private static Point2d Project(Point3D point, Point3D origin, Vector3D u, Vector3D v, CutSet cut)
        {
            Vector3D relative = point - origin;
            return new Point2d((Vector3D.DotProduct(relative, u) * 1000 + cut.ShowWidth / 2.0) * cut.scaleSize,
                (cut.ShowHeight / 2.0 - Vector3D.DotProduct(relative, v) * 1000) * cut.scaleSize);
        }

        /// <summary>
        /// 沿基准线法向匹配两路截面点，重叠处取均值。仅在相邻原像素列之间插值，并保留两路的未配对有效点以补全截面。
        /// </summary>
        /// <param name="reference">基准线相机的截面点和原始采集列，作为两路配对的采样参考。</param>
        /// <param name="other">另一相机按原始采集列顺序排列的截面点。</param>
        /// <param name="line">有效截面基准线，与轮廓使用同一坐标单位。</param>
        /// <param name="blendedCount">输出配对后由两路数据共同计算的点数，供预览报告配对覆盖情况。</param>
        /// <returns>按基准线切向排序的融合点集。</returns>
        internal static Point2d[] Merge((Point2d Point, double Column)[] reference, (Point2d Point, double Column)[] other,
            BaseLineResult line, out int blendedCount)
        {
            /// <summary>求点在基准线切向的坐标，用于定位对应法线。</summary>
            /// <param name="p">与基准线同坐标的截面点。</param>
            /// <returns>从基准点起算的有符号切向距离。</returns>
            double Along(Point2d p) => (p.X - line.X) * line.Vx + (p.Y - line.Y) * line.Vy;
            /// <summary>求截面点到基准线的有符号法向距离，用于融合重叠样本。</summary>
            /// <param name="p">与基准线同坐标的截面点。</param>
            /// <returns>从基准点起算的有符号法向距离。</returns>
            double Across(Point2d p) => -(p.X - line.X) * line.Vy + (p.Y - line.Y) * line.Vx;
            var samples = reference.Select(p => (Point: p.Point, Along: Along(p.Point), Across: Across(p.Point)))
                .Where(p => SizeCorrectionMatrix.IsFinite(p.Along) && SizeCorrectionMatrix.IsFinite(p.Across))
                .OrderBy(p => p.Along).ToArray();
            double[] along = samples.Select(p => p.Along).ToArray();
            var matches = new (double Across, int First, int Last)?[samples.Length];
            var used = new bool[other.Length];
            blendedCount = 0;

            // 用有序采样限制搜索区间，避免对全帧两路轮廓做逐点笛卡儿积。
            for (int last = 0; last < other.Length; last++)
            {
                Match(last, last);
                if (last > 0 && Math.Abs(other[last].Column - other[last - 1].Column) == 1) Match(last - 1, last);
            }

            var merged = new List<Point2d>(samples.Length + other.Length);
            for (int i = 0; i < samples.Length; i++)
            {
                if (!matches[i].HasValue)
                {
                    merged.Add(samples[i].Point);
                    continue;
                }
                var pair = matches[i].Value;
                blendedCount++;
                used[pair.First] = used[pair.Last] = true;
                double delta = (pair.Across - samples[i].Across) / 2;
                merged.Add(new Point2d(samples[i].Point.X - line.Vy * delta, samples[i].Point.Y + line.Vx * delta));
            }
            for (int i = 0; i < other.Length; i++)
                if (!used[i] && SizeCorrectionMatrix.IsFinite(other[i].Point.X) && SizeCorrectionMatrix.IsFinite(other[i].Point.Y))
                    merged.Add(other[i].Point);

            return merged.OrderBy(Along).ToArray();

            /// <summary>更新当前线段覆盖范围内每条法线的最近交点，避免把两个轮廓分支同时平均。</summary>
            /// <param name="first">另一相机线段的首点索引，可与 last 相同以处理孤立点。</param>
            /// <param name="last">另一相机线段的末点索引，与首点间最多相隔一个原像素列。</param>
            void Match(int first, int last)
            {
                double a = Along(other[first].Point), b = Along(other[last].Point);
                double c = Across(other[first].Point), d = Across(other[last].Point);
                if (!SizeCorrectionMatrix.IsFinite(a) || !SizeCorrectionMatrix.IsFinite(b)
                    || !SizeCorrectionMatrix.IsFinite(c) || !SizeCorrectionMatrix.IsFinite(d)) return;
                const double epsilon = 1e-7;
                double min = Math.Min(a, b) - epsilon, max = Math.Max(a, b) + epsilon;
                int i = Array.BinarySearch(along, min);
                if (i < 0) i = ~i;
                while (i > 0 && along[i - 1] >= min) i--;
                for (; i < along.Length && along[i] <= max; i++)
                {
                    double fraction = Math.Abs(b - a) > epsilon ? (along[i] - a) / (b - a)
                        : d == c ? 0 : (samples[i].Across - c) / (d - c);
                    fraction = Math.Min(1, Math.Max(0, fraction));
                    double across = c + fraction * (d - c);
                    var prior = matches[i];
                    if (prior.HasValue && Math.Abs(prior.Value.Across - samples[i].Across) <= Math.Abs(across - samples[i].Across))
                        continue;
                    matches[i] = (across, fraction < 1 ? first : last, fraction > 0 ? last : first);
                }
            }
        }
    }
}

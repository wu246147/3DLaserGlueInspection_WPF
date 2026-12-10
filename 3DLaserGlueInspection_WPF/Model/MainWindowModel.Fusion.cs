using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenCvSharp;
using Wpf_Replace_halcon;

namespace _3DLaserGlueInspection
{
    public partial class MainWindowModel
    {
        /// <summary>采集关闭的融合分段及关闭时刻，以 Stopwatch 刻度保存；由采集线程发布。</summary>
        private readonly ConcurrentDictionary<int, long> closedFusionSegments = new ConcurrentDictionary<int, long>();
        /// <summary>已完成全部宽高判定的融合分段，由 Cam1 工作者发布给检测主线程。</summary>
        private readonly ConcurrentDictionary<int, byte> completedFusionSegments = new ConcurrentDictionary<int, byte>();
        /// <summary>跨相机实际帧到 Cam1 参数位置的映射，供结果查看和 NG 图保存读取。</summary>
        private readonly ConcurrentDictionary<(string Camera, int Segment, int Image), int> fusionParameters
            = new ConcurrentDictionary<(string, int, int), int>();
        /// <summary>每个已匹配原图到本截面主相机的结果帧映射，供图片列表和轨迹回看。</summary>
        private readonly ConcurrentDictionary<(int Camera, int Segment, int Image), (int Camera, int Image)> fusionReviewFrames
            = new ConcurrentDictionary<(int, int, int), (int, int)>();
        /// <summary>保存结果的筛选参数和画布坐标模式，键为实际判定相机、检测段和原图时间键。</summary>
        private readonly ConcurrentDictionary<(string Camera, int Segment, long Key), (ImageSet Settings, bool Projected)> fusionPlotSettings
            = new ConcurrentDictionary<(string, int, long), (ImageSet, bool)>();
        /// <summary>融合工作线程发布的最新可绘制结果；界面定时取样，新一轮释放轮廓前在界面线程清空。</summary>
        private FusionDisplayFrame latestFusionDisplayFrame;

        /// <summary>
        /// 记录已完成的投影截面与绘图参数，使界面在检测期间可直接读到同一帧的结果。
        /// 发布后各引用按只读使用，矩阵仍由本轮检测结果容器持有，由下一轮初始化统一释放。
        /// </summary>
        internal sealed class FusionDisplayFrame
        {
            /// <summary>本帧所在检测段，提供画布尺寸、缩放和偏移。</summary>
            internal readonly CutSet Cut;
            /// <summary>已完成的检测结果，包含本帧显示参数、尺寸和各项判定。</summary>
            internal readonly LaserSectionFusion.Result Result;
            /// <summary>该截面上非空的投影轮廓。</summary>
            internal readonly Mat Contour;
            /// <summary>该截面的胶区域，未找到有效胶区域时为空。</summary>
            internal readonly Mat Region;
            /// <summary>该截面胶区域的外接矩形，未找到有效胶区域时为空。</summary>
            internal readonly Mat Rectangle;

            /// <summary>关联本帧轮廓、判定及绘图所需的只读数据，以便 UI 线程一次读取完整帧。</summary>
            /// <param name="cut">本帧所在的非空检测段配置，处理期间保持不变。</param>
            /// <param name="result">已完成判定的本帧结果，提供实际检测参数、尺寸和判定。</param>
            /// <param name="contour">已经保存的非空投影轮廓，由检测结果容器持有。</param>
            /// <param name="region">已经保存的胶区域，未找到区域时为空。</param>
            /// <param name="rectangle">已经保存的胶区域外接矩形，未找到区域时为空。</param>
            /// <remarks>由融合工作线程创建。界面只在当轮读取矩阵，不承担释放责任。</remarks>
            internal FusionDisplayFrame(CutSet cut, LaserSectionFusion.Result result, Mat contour, Mat region, Mat rectangle)
            {
                Cut = cut;
                Result = result;
                Contour = contour;
                Region = region;
                Rectangle = rectangle;
            }
        }

        /// <summary>界面轮询当前产品最新的可绘制截面，尚无已完成结果时为空。</summary>
        internal FusionDisplayFrame LatestFusionDisplayFrame => Volatile.Read(ref latestFusionDisplayFrame);

        /// <summary>按 Cam1 时间及起点对齐分段，提交单路或双路投影检测结果及最新可显示截面；常规缺输入时发布跳帧状态。</summary>
        /// <param name="cut">本段检测参数，当前批次执行期间按只读使用。</param>
        /// <param name="segment">从零开始的段索引。</param>
        /// <param name="group">当前车型对应的相机标定组名。</param>
        /// <param name="mapper">当前产品的二维轨迹映射，允许为空，缺失时按示教轨迹绘制。</param>
        /// <param name="rows">各段已经示教的二维轨迹行坐标。</param>
        /// <param name="columns">各段已经示教的二维轨迹列坐标。</param>
        /// <param name="angles">各段已经示教的二维轨迹显示角度。</param>
        /// <param name="ngImages">本批次 NG 清单，由现有结果保存流程消费。</param>
        /// <remarks>仅 Cam1 工作者写融合结果。必须在本段原图释放前运行，完成标志发布后主线程才可反馈机器人。</remarks>
        private void ProcessFusionSegment(CutSet cut, int segment, string group, ProjectionMapper mapper,
            List<double>[] rows, List<double>[] columns, List<double>[] angles, ConcurrentQueue<NgImageResultRecord> ngImages)
        {
            /// <summary>读取当前段此路相机的原始时间键序列。</summary>
            /// <param name="camera">相机索引，从零开始。</param>
            /// <returns>可读已发布帧的同步序列；相机未启用时为空。</returns>
            IList<long> Keys(int camera)
            {
                string name = "Cam" + (camera + 1);
                return ImageKeys.TryGetValue(name, out var segments) && segment < segments.Count ? segments[segment] : null;
            }

            /// <summary>与采集写入共用图像字典锁，借用已发布的原图。</summary>
            /// <param name="camera">相机索引，从零开始。</param>
            /// <param name="time">原图的主机时间键。</param>
            /// <returns>由采集批次持有的原图；缺帧时为空，调用方不可释放。</returns>
            Mat ImageFor(int camera, long time)
            {
                string name = "Cam" + (camera + 1);
                if (!Images.TryGetValue(name, out var segments) || segment >= segments.Count) return null;
                var images = segments[segment];
                lock (images) return images.TryGetValue(time, out Mat image) ? image : null;
            }

            /// <summary>取得包围图像时刻的机器人位姿，用于时间对齐的三维坐标转换。</summary>
            /// <param name="time">图像主机时间键。</param>
            /// <returns>插值位姿；没有包围有效样本时为空。</returns>
            PoseParameters PoseAt(long time) => LaserSectionFusion.InterpolatePose(robotPoseKeys, robotPoseValues, time);

            var reference = Keys(0);
            var start = cut.ImageStartReferences != null && cut.ImageStartReferences.Length > 0 ? cut.ImageStartReferences[0] : null;
            var matcher = start != null && start.UsesSequenceMatching && start.IsValid ? new ImageStartSequenceMatcher(start) : null;
            long alignmentKey = GetRuntimeAlignmentKey("Cam1", segment);
            int? offset = start == null ? (int?)0 : null;
            if (offset.HasValue) runtimeImageParameterOffsets[alignmentKey] = offset.Value;
            int imageId = 0, consecutiveNg = 0;
            PoseParameters lengthStart = null;
            Point3D? previousCenter = null;
            string lastSkip = null;
            try
            {
                while (!stop && bRobotRun)
                {
                    bool closed = closedFusionSegments.TryGetValue(segment, out long closedAt);
                    if (imageId >= reference.Count)
                    {
                        if (!closed)
                        {
                            Thread.Sleep(5);
                            continue;
                        }
                        if (!offset.HasValue && matcher?.Complete() == true)
                        {
                            offset = matcher.MatchedImageId.Value - start.ParameterId;
                            runtimeImageParameterOffsets[alignmentKey] = offset.Value;
                            imageId = 0;
                            continue;
                        }
                        if (!offset.HasValue)
                        {
                            partResult = totalResult = false;
                            ShowMessage($"Cam1 第 {segment + 1} 段未找到涂胶对齐起点。", LogType.ng);
                        }
                        if (reference.Count == 0)
                        {
                            partResult = totalResult = false;
                            ShowMessage($"第 {segment + 1} 段没有采集到用于融合对齐的 Cam1 图像。", LogType.ng);
                        }
                        break;
                    }

                    long key = reference[imageId];
                    PoseParameters pose = PoseAt(key);
                    long latestPoseKey = robotPoseKeys.Count == 0 ? long.MinValue : robotPoseKeys[robotPoseKeys.Count - 1];
                    bool inputsReady = closed;
                    if (!inputsReady)
                    {
                        inputsReady = reference.Count > imageId + 1;
                        for (int i = 1; i < 4 && inputsReady; i++)
                        {
                            if (i >= cut.CamEnabled.Count || !cut.CamEnabled[i]) continue;
                            IList<long> cameraKeys = Keys(i);
                            if (cameraKeys != null)
                            {
                                int count = cameraKeys.Count;
                                inputsReady = count > 0 && cameraKeys[count - 1] >= key;
                            }
                        }
                    }

                    long lastMatchedKey = key;
                    if (inputsReady)
                        for (int i = 1; i < 4; i++)
                        {
                            if (i >= cut.CamEnabled.Count || !cut.CamEnabled[i]) continue;
                            IList<long> keys = Keys(i);
                            int match = LaserSectionFusion.MatchImage(reference, imageId, keys);
                            if (match >= 0) lastMatchedKey = Math.Max(lastMatchedKey, keys[match]);
                        }

                    // 实机等待最后一批机器人位姿到达，仿真则等文件内位姿读完。缺测时交给本帧的跳过规则。
                    bool canWaitForPose = !taskRobot.IsCompleted && (!closed || simulation
                        || Stopwatch.GetTimestamp() - closedAt < Stopwatch.Frequency / 4);
                    if (!inputsReady || (latestPoseKey < lastMatchedKey && canWaitForPose))
                    {
                        Thread.Sleep(5);
                        continue;
                    }

                    Point3D? center = null;
                    if (pose != null)
                    {
                        try { center = LaserSectionFusion.ReadCenter(Params, group, pose); }
                        catch (InvalidOperationException ex)
                        {
                            // 七轴单帧预测失败时将该帧留给截面检测报告，其他帧仍可正常处理。
                            if (!offset.HasValue && lastSkip != ex.Message)
                                ShowMessage($"第 {segment + 1} 段 Cam1 起点搜索跳过图片 {imageId}：{ex.Message}", LogType.warn);
                            lastSkip = ex.Message;
                        }
                    }
                    if (!offset.HasValue)
                    {
                        if (center.HasValue && start.ParameterId < cut.ImageNum
                            && start.HandEyeType == (int)Params.CamHandEyeType[group])
                        {
                            var point = new ImageStartPoint(center.Value.X, center.Value.Y, center.Value.Z);
                            int? match = matcher != null
                                ? (matcher.AddPoint(imageId, point) ? matcher.MatchedImageId : null)
                                : !start.UsesSequenceMatching && start.IsStartCandidate(point.X, point.Y, point.Z) ? (int?)imageId : null;
                            if (match.HasValue)
                            {
                                offset = match.Value - start.ParameterId;
                                runtimeImageParameterOffsets[alignmentKey] = offset.Value;
                                imageId = 0;
                                continue;
                            }
                        }
                        imageId++;
                        continue;
                    }

                    int parameter = ImageParameterAlignment.GetParameterId(imageId, offset, cut.ImageNum);
                    if (parameter < 0) { imageId++; previousCenter = center; continue; }

                    Mat contour = null, region = new Mat(), rectangle = new Mat();
                    try
                    {
                        int cross = parameter - cut.StartImageIndex;
                        bool showThisFrame = cross >= 0 && parameter <= cut.EndImageIndex && cross % displayIntervalID == 0;
                        var result = LaserSectionFusion.Evaluate(cut, parameter, imageId, Params, group, Keys, ImageFor,
                            PoseAt, out contour, ref region, ref rectangle, collectDisplayPoints: showThisFrame);
                        if (!result.SkipWithoutLog && result.SkipReason != null && result.SkipReason != lastSkip)
                            ShowMessage($"第 {segment + 1} 段参数 {parameter} 跳过：{result.SkipReason}", LogType.warn);
                        lastSkip = result.SkipReason;
                        for (int i = 0; i < result.ImageIds.Length; i++)
                            if (result.ImageIds[i] >= 0)
                                fusionParameters.TryAdd(("Cam" + (i + 1), segment, result.ImageIds[i]), parameter);

                        if (result.Inspected)
                        {
                            Mat displayContour = null, displayRegion = null, displayRectangle = null;
                            string main = "Cam" + (result.Main + 1);
                            int mainImageId = result.ImageIds[result.Main];
                            long mainKey = Keys(result.Main)[mainImageId];
                            int ngLimit = Math.Max(1, cut.consecutiveNGCount);
                            consecutiveNg = result.Verdict.Result ? 0 : Math.Min(ngLimit, consecutiveNg + 1);
                            if (consecutiveNg >= ngLimit) partResult = totalResult = false;
                            glueDataDict[main][segment][mainKey] = result.Data;
                            glueResultDict[main][segment][mainKey] = result.Verdict;
                            if (contour != null && !contour.Empty())
                            {
                                if (outLineDict[main][segment].TryGetValue(mainKey, out Mat old)) old.Dispose();
                                outLineDict[main][segment][mainKey] = displayContour = contour;
                                contour = null;
                            }
                            if (result.HasGlue)
                            {
                                if (glueRegionDict[main][segment].TryGetValue(mainKey, out Mat oldRegion)) oldRegion.Dispose();
                                if (glueSmallRectRegionDict[main][segment].TryGetValue(mainKey, out Mat oldRect)) oldRect.Dispose();
                                glueRegionDict[main][segment][mainKey] = displayRegion = region;
                                glueSmallRectRegionDict[main][segment][mainKey] = displayRectangle = rectangle;
                                region = rectangle = null;
                                if (previousCenter.HasValue && center.HasValue)
                                    glueVols[main][segment][mainKey] = result.Data.glueArea * (center.Value - previousCenter.Value).Length * 1000;
                            }
                            fusionPlotSettings[(main, segment, mainKey)] = (result.PlotSettings, true);
                            for (int camera = 0; camera < result.ImageIds.Length; camera++)
                                if (result.ImageIds[camera] >= 0)
                                    fusionReviewFrames[(camera, segment, result.ImageIds[camera])] = (result.Main, mainImageId);
                            if (!result.Verdict.Result)
                                RegisterNgImage(ngImages, new NgImageResultRecord(main, segment, mainImageId, mainKey));
                            if (cut.glueLenthDetEnable && pose != null && parameter > cut.glueStartID && parameter < cut.glueEndID
                                && result.Data.glueWidth > cut.glueWidthThre)
                            {
                                if (lengthStart == null)
                                {
                                    lengthStart = pose;
                                    glueLenthResultStartIDDict["Cam1"][segment] = parameter;
                                    glueLenthResultStartPoseDict["Cam1"][segment] = pose;
                                }
                                glueLenthResultEndIDDict["Cam1"][segment] = parameter;
                                glueLenthResultEndPoseDict["Cam1"][segment] = pose;
                                var displacement = new Vector3D(pose.x - lengthStart.x, pose.y - lengthStart.y, pose.z - lengthStart.z);
                                glueLenthDict["Cam1"][segment] = displacement.Length * 1000;
                            }
                            // 时间匹配保证每张主相机原图只用于一个截面。发布只读引用，界面无需等待下一段或复制点云。
                            if (displayContour != null)
                                Volatile.Write(ref latestFusionDisplayFrame,
                                    new FusionDisplayFrame(cut, result, displayContour, displayRegion, displayRectangle));
                        }
                        PublishFusionRow(segment, imageId, result);
                        if (result.DisplayPoints?.Length > 0)
                        {
                            var x = new List<double>(result.DisplayPoints.Length);
                            var y = new List<double>(result.DisplayPoints.Length);
                            var z = new List<double>(result.DisplayPoints.Length);
                            var colors = new List<double>(result.DisplayPoints.Length);
                            double range = (cut.ShowColorMax - cut.ShowColorMin) / 1000;
                            foreach (Point3D point in result.DisplayPoints)
                            {
                                x.Add(point.X);
                                y.Add(point.Y);
                                z.Add(point.Z);
                                colors.Add(range > 0 ? (point.Z - cut.ShowColorMin / 1000) / range : 0);
                            }
                            Disp3DPointControlEvent(x, y, z, colors);
                        }
                        if (result.Inspected && cross >= 0 && parameter <= cut.EndImageIndex)
                        {
                            System.Windows.Point? position = null;
                            double angle = 45;
                            if (mapper?.isCalib() == true && center.HasValue)
                            {
                                Point3D point = center.Value;
                                double[] coordinate = mapper.To2D(new[] { point.X, point.Y, point.Z });
                                position = new System.Windows.Point(coordinate[0], coordinate[1]);
                            }
                            else if (segment < rows.Length && rows[segment] != null && cross < rows[segment].Count)
                            {
                                position = new System.Windows.Point(columns[segment][cross], rows[segment][cross]);
                                angle = angles[segment][cross];
                            }
                            if (position.HasValue)
                            {
                                string main = "Cam" + (result.Main + 1);
                                long actual = Keys(result.Main)[result.ImageIds[result.Main]];
                                var trajectory = glue2DCheckPoint[main][segment];
                                lock (trajectory) trajectory[actual] = position.Value;
                                hWindowNumericalModelDiagramDispCross(position.Value.Y, position.Value.X, angle, cut.Size,
                                    result.Verdict.Result ? Colors.Green : Colors.Red, (segment, imageId));
                            }
                        }
                    }
                    finally
                    {
                        contour?.Dispose();
                        region?.Dispose();
                        rectangle?.Dispose();
                    }
                    previousCenter = center;
                    imageId++;
                }
            }
            catch (Exception ex)
            {
                partResult = totalResult = false;
                ShowMessage($"第 {segment + 1} 段融合处理失败：{ex}", LogType.ng);
            }
            finally
            {
                completedFusionSegments[segment] = 0;
            }
        }

        /// <summary>把实际配帧和唯一的检测结果写入以 Cam1 原图为行号的结果列表。</summary>
        /// <param name="segment">从零开始的当前检测段。</param>
        /// <param name="imageId">Cam1 原始图片 ID；该段结果行按此序号排列。</param>
        /// <param name="result">完成后的只读选机、图像 ID 及检测状态。</param>
        private void PublishFusionRow(int segment, int imageId, LaserSectionFusion.Result result)
        {
            int rowIndex = dataGridViewImageListRowsStartPoint[segment] + imageId;
            var batch = currentNgImages;
            System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!ReferenceEquals(batch, currentNgImages) || rowIndex >= mainModel.ImageResultRecords.Count) return;
                var row = mainModel.ImageResultRecords[rowIndex];
                /// <summary>生成当前相机匹配原图的行显示编号。</summary>
                /// <param name="camera">相机索引，从零开始。</param>
                /// <returns>段和帧编号，缺图时为空字符串。</returns>
                string Key(int camera) => result.ImageIds[camera] < 0 ? string.Empty : $"{segment}:{result.ImageIds[camera]}";
                /// <summary>主相机单元格显示本帧判定，邻机标记参与融合。</summary>
                /// <param name="camera">要显示的相机索引，从零开始。</param>
                /// <returns>OK、NG、跳过、融合或空字符串。</returns>
                string Verdict(int camera)
                {
                    if (camera != (result.Main < 0 ? 0 : result.Main)) return camera == result.Neighbor ? "融合" : "";
                    return result.Inspected ? (result.Verdict.Result ? "OK" : "NG") : "跳过";
                }
                row.Cam1 = Key(0);
                row.Cam2 = Key(1);
                row.Cam3 = Key(2);
                row.Cam4 = Key(3);
                row.Cam1Result = Verdict(0);
                row.Cam2Result = Verdict(1);
                row.Cam3Result = Verdict(2);
                row.Cam4Result = Verdict(3);
            }));
        }

        /// <summary>定位普通图片列表或轨迹点选对应的融合结果原图。</summary>
        /// <param name="camera">被选原图的相机索引，轨迹点使用 Cam1，即 0。</param>
        /// <param name="segment">从零开始的检测段。</param>
        /// <param name="image">被选原图的实际图片 ID。</param>
        /// <param name="frame">成功时输出保存判定结果的主相机索引和实际图片 ID。</param>
        /// <returns>该图像参与了已经发布的融合段判定时为 true。</returns>
        internal bool TryGetFusionReviewFrame(int camera, int segment, int image, out (int Camera, int Image) frame)
        {
            return fusionReviewFrames.TryGetValue((camera, segment, image), out frame);
        }

        /// <summary>读取结果实际使用的检测参数及坐标模式，供普通图片和 NG 回看定位正确画布。</summary>
        /// <param name="camera">实际提交判定的相机名称。</param>
        /// <param name="segment">从零开始的检测段。</param>
        /// <param name="key">该相机原图的时间键。</param>
        /// <param name="fallback">单路旧结果的参数；没有融合快照时直接返回。</param>
        /// <returns>检测参数快照及截面投影标记；缺少快照时返回 fallback 和原相机坐标标记，参数按只读使用。</returns>
        internal (ImageSet Settings, bool Projected) GetResultPlotSettings(string camera, int segment, long key, ImageSet fallback)
        {
            return fusionPlotSettings.TryGetValue((camera, segment, key), out var settings) ? settings : (fallback, false);
        }
    }
}


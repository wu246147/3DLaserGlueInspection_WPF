using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OpenCvSharp;

namespace _3DLaserGlueInspection.subForm
{
    public partial class WindowVision
    {
        /// <summary>画面下拉框中融合截面的索引；与 WindowVision.xaml 的选项顺序一致。</summary>
        private const int LaserSectionView = 6;
        /// <summary>画面下拉框中三维涂胶检测结果的索引。</summary>
        private const int GlueDetectionResultView = 3;
        /// <summary>仅在切换到已计算的专用检测结果时为 true，使同步的下拉框事件直接显示该结果。</summary>
        private bool showingPreparedGlueResult;
        /// <summary>当前段开启融合且界面处于普通浏览时，三维涂胶结果页按在线规则重检当前位置。</summary>
        private bool IsFusionInspectionActive => cutSet?.UseLaserSectionFusion == true
            && !showingPreparedGlueResult && !isAuto && !isCorrectingRange;
        /// <summary>当前设置窗口已经提示过的参数位置与相机组合，防止重复刷新时反复弹窗。</summary>
        private readonly HashSet<(CutSet Cut, int Parameter, int Main, int Neighbor, int BaseLine)> fusionWarnings
            = new HashSet<(CutSet, int, int, int, int)>();
        /// <summary>回填新段配置时设为 true，阻止界面事件写回模型。</summary>
        private bool loadingFusionSettings;

        /// <summary>从选中段读取融合开关、夹角阈值和胶向中心点数，回填控件时暂停写入。</summary>
        /// <param name="settings">当前检测段，提供已加载的融合参数。</param>
        private void LoadFusionSettings(CutSet settings)
        {
            loadingFusionSettings = true;
            try
            {
                laserSectionFusionCheck.IsChecked = settings.UseLaserSectionFusion;
                laserSectionFusionAngle.Text = settings.LaserSectionFusionAngle.ToString("G", CultureInfo.CurrentCulture);
                laserSectionCenterPointCount.Text = settings.LaserSectionCenterPointCount.ToString(CultureInfo.CurrentCulture);
            }
            finally { loadingFusionSettings = false; }
        }

        /// <summary>保存段级融合配置，刷新配帧、夹角和正在显示的融合预览或单帧检测结果。</summary>
        /// <param name="sender">融合开关、角度或中心点数输入控件。</param>
        /// <param name="e">勾选状态或失去焦点事件，不修改其标记。</param>
        /// <remarks>在 UI 线程执行。启用旧配置时保留当前相机或第一个已启用的基准线，其余相机的基准框继续保留。</remarks>
        private void LaserSectionFusionSettings_Changed(object sender, RoutedEventArgs e)
        {
            int index = cutSetListBox?.SelectedIndex ?? -1;
            if (loadingFusionSettings || set == null || index < 0 || index >= set.CutSets.Count
                || laserSectionFusionCheck == null || laserSectionFusionAngle == null || laserSectionCenterPointCount == null) return;

            CutSet current = set.CutSets[index];
            bool enabled = laserSectionFusionCheck.IsChecked == true;
            bool modeChanged = current.UseLaserSectionFusion != enabled;
            bool calculationChanged = false;
            if (double.TryParse(laserSectionFusionAngle.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double angle)
                && angle >= 0 && angle <= 180)
            {
                calculationChanged = current.LaserSectionFusionAngle != angle;
                current.LaserSectionFusionAngle = angle;
            }
            else
            {
                laserSectionFusionAngle.Text = current.LaserSectionFusionAngle.ToString("G", CultureInfo.CurrentCulture);
            }
            if (int.TryParse(laserSectionCenterPointCount.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int pointCount)
                && pointCount >= 2)
            {
                calculationChanged |= current.LaserSectionCenterPointCount != pointCount;
                current.LaserSectionCenterPointCount = pointCount;
            }
            else
            {
                laserSectionCenterPointCount.Text = current.LaserSectionCenterPointCount.ToString(CultureInfo.CurrentCulture);
            }
            current.UseLaserSectionFusion = enabled;
            isAlter |= modeChanged || calculationChanged;
            if (modeChanged)
            {
                int preferred = selectCamListBox.SelectedIndex;
                if (enabled)
                {
                    for (int parameter = 0; parameter < current.ImageNum; parameter++)
                    {
                        int source = LaserSectionFusion.GetSettings(current, preferred, parameter)?.isUseBaseLine == true
                            ? preferred : -1;
                        for (int camera = 0; source < 0 && camera < current.imageSet.Count; camera++)
                            if (LaserSectionFusion.GetSettings(current, camera, parameter)?.isUseBaseLine == true) source = camera;
                        if (source >= 0) LaserSectionFusion.SelectBaseLine(current, parameter, source);
                    }
                }
                RebuildImageParameterAlignment();
                RefreshParameterImageList();
                SelectedCamAndImage();
            }
            else if (calculationChanged)
            {
                if (showImageComboBox.SelectedIndex == GlueDetectionResultView && IsFusionInspectionActive)
                    UpdateFusionView(LaserSectionFusion.EvaluationMode.Inspection);
                else
                    UpdateFusionPreview(showImageComboBox.SelectedIndex == LaserSectionView);
            }
        }

        /// <summary>打开当前参数位置的融合截面预览。切换画面时由画面事件保存原图编辑并刷新，已在预览页时直接重绘。</summary>
        /// <param name="sender">触发本次预览的按钮。</param>
        /// <param name="e">单击事件，只读使用。</param>
        /// <remarks>仅由 UI 线程调用。自动检测或范围矫正期间保留当前画面，避免与其争用结果控件。</remarks>
        private void OpenFusionPreview_Click(object sender, RoutedEventArgs e)
        {
            if (isAuto || isCorrectingRange) return;
            if (showImageComboBox.SelectedIndex != LaserSectionView)
            {
                showImageComboBox.SelectedIndex = LaserSectionView;
                return;
            }
            UpdateFusionPreview(true);
        }

        /// <summary>切换到三维涂胶结果页，显示调用方已计算的单路检测、点云切片或矫正结果。</summary>
        /// <remarks>必须在 UI 线程调用，调用前先保存轮廓和判定。仅在同步切换画面期间抑制重新计算，下一次普通浏览仍按检测段配置执行。</remarks>
        private void ShowPreparedGlueResult()
        {
            showingPreparedGlueResult = true;
            try
            {
                showImageComboBox.SelectedIndex = -1;
                showImageComboBox.SelectedIndex = GlueDetectionResultView;
            }
            finally { showingPreparedGlueResult = false; }
        }

        /// <summary>刷新原始夹角和预览选机状态，可预览单路或双路的投影截面及有效基准线。</summary>
        /// <param name="render">为 true 时提取所选相机的激光并绘制投影截面，为 false 时仅计算夹角和选机。</param>
        /// <remarks>在设置窗口的 UI 线程调用，使用窗口当前加载的配置、图片及位姿。</remarks>
        private void UpdateFusionPreview(bool render)
        {
            UpdateFusionView(render ? LaserSectionFusion.EvaluationMode.Preview : LaserSectionFusion.EvaluationMode.PreviewSelection);
        }

        /// <summary>以在线相同的时序数据和相机配置计算离线截面，供预览、正式检测和尺寸试算复用。</summary>
        /// <param name="current">检测段参数，调用期间按只读使用。</param>
        /// <param name="segment">从零开始的检测段索引。</param>
        /// <param name="parameter">当前对齐后的参数 ID。</param>
        /// <param name="anchor">与参数 ID 对齐的 Cam1 实际图片 ID。</param>
        /// <param name="mode">选择截面计算、尺寸试算或正式检测。</param>
        /// <param name="contour">输出截面矩阵，调用方负责释放。</param>
        /// <param name="region">正式检测胶区矩阵，其他模式允许为空。</param>
        /// <param name="rectangle">正式检测外接矩形，其他模式允许为空。</param>
        /// <returns>选机、基准线和所选模式的计算结果。</returns>
        /// <remarks>后台试算期间须锁定界面及数据源；借用的原图和位姿在返回前须有效。</remarks>
        private LaserSectionFusion.Result EvaluateOfflineSection(CutSet current, int segment, int parameter, int anchor,
            LaserSectionFusion.EvaluationMode mode, out Mat contour, ref Mat region, ref Mat rectangle)
        {
            return LaserSectionFusion.Evaluate(current, parameter, anchor, Params, CamParamName,
                camera => GetActualImageKeys(segment, camera),
                (camera, key) => segment < Images.Count && Images[segment].TryGetValue("Cam" + (camera + 1), out var images)
                    && images.TryGetValue(key, out Mat image) ? image : null,
                GetAlignmentRobotPose, out contour, ref region, ref rectangle, mode);
        }

        /// <summary>按在线规则构建未缩放的融合截面，用固定点云及基准线迭代求解尺寸矩阵。</summary>
        /// <param name="current">用于配帧和选机的检测段，调用期间不得修改。</param>
        /// <param name="segment">从零开始的检测段索引。</param>
        /// <param name="parameter">待矫正的参数 ID，用于查找 Cam1 锚点。</param>
        /// <param name="widths">界面实测整胶、左侧和右侧宽度的文本快照，按实际检测侧别取其中一项，单位为毫米。</param>
        /// <param name="height">实测胶高，单位为毫米，须为有效正数。</param>
        /// <returns>试算结果及成功时的矩阵；调用方负责释放结果。失败时矩阵为空且结果含提示。</returns>
        /// <remarks>只修改试算/检测副本；原始截面在返回前释放，调用者在 UI 线程提交成功矩阵。</remarks>
        private (CorrectionFrameResult Outcome, SizeCorrectionMatrix Matrix) CalibrateFusionFrame(CutSet current, int segment,
            int parameter, (string Whole, string Left, string Right) widths, double height)
        {
            Mat contour = null, region = null, rectangle = null;
            CorrectionFrameResult outcome = null;
            try
            {
                int anchor = GetAlignedImageId(segment, 0, parameter);
                if (anchor < 0) throw new InvalidOperationException("当前参数位置没有时间对齐的 Cam1 原图。");
                var section = EvaluateOfflineSection(current, segment, parameter, anchor,
                    LaserSectionFusion.EvaluationMode.Calibration, out contour, ref region, ref rectangle);
                if (section.SkipReason != null || contour == null || contour.Empty())
                    throw new InvalidOperationException(section.SkipReason ?? "当前参数位置没有可矫正的投影截面。");

                ImageSet candidate = section.PlotSettings;
                double width = ParseActualCorrectionWidth(candidate, widths);
                outcome = CalibrateCorrectionContourWithRoi(contour, candidate, width, height, section.SectionLine, null);
                return (outcome, candidate.GetSizeCorrectionMatrix());
            }
            catch (Exception ex)
            {
                outcome?.Dispose();
                return (new CorrectionFrameResult { Error = ex.Message }, null);
            }
            finally { contour?.Dispose(); }
        }

        /// <summary>将一个有效尺寸矩阵同步到所选参数范围内的全部相机，先生成各自独立的参数和基准框，再统一提交。</summary>
        /// <param name="current">融合检测段，包含实际已配置的相机参数列表。</param>
        /// <param name="first">起始参数 ID，含此位置。</param>
        /// <param name="last">结束参数 ID，含此位置。</param>
        /// <param name="matrix">要同步的有效尺寸矩阵，各帧保存独立副本。</param>
        /// <remarks>在设置界面写入。原图框保留原始位置；旧轮廓框通过原矩阵和新矩阵还原同一检测位置。</remarks>
        private static void SetFusionCorrectionMatrix(CutSet current, int first, int last, SizeCorrectionMatrix matrix)
        {
            if (first < 0 || last < first || last >= current.ImageNum)
                throw new InvalidOperationException("矫正范围没有对应的图像参数。");
            matrix.Validate();
            var changes = new List<KeyValuePair<ImageSet, ImageSet>>();
            foreach (var camera in current.imageSet)
            {
                for (int parameter = first; parameter <= last && parameter < camera.Count; parameter++)
                {
                    ImageSet frame = camera[parameter];
                    if (frame == null) continue;
                    ImageSet replacement = frame.Clone();
                    bool oldMatrixValid;
                    try { oldMatrixValid = frame.GetSizeCorrectionMatrix().IsValid; }
                    catch (InvalidOperationException) { oldMatrixValid = false; }
                    if (oldMatrixValid) ApplyCorrectionMatrix(replacement, matrix);
                    else replacement.sizeCorrectionMatrix = matrix.Clone();
                    changes.Add(new KeyValuePair<ImageSet, ImageSet>(frame, replacement));
                }
            }
            foreach (var change in changes)
                CommitCorrectionParameters(change.Key, change.Value);
        }

        /// <summary>进入或刷新融合模式的正式检测结果页，以在线流程显示刚提交的矫正结果。</summary>
        /// <remarks>须在 UI 线程且检测参数可编辑时调用；原图编辑所引用的相机参数维持原选中项。</remarks>
        private void ShowFusionInspectionResult()
        {
            if (showImageComboBox.SelectedIndex == GlueDetectionResultView)
                UpdateFusionView(LaserSectionFusion.EvaluationMode.Inspection);
            else
                showImageComboBox.SelectedIndex = GlueDetectionResultView;
        }

        /// <summary>从同一 Cam1 参数位置统一配帧并按阈值选机，显示截面预览或检测结果。当前编辑相机的夹角回显三位小数。</summary>
        /// <param name="mode">选机模式仅刷新夹角并检查基准线配置，预览模式绘制投影几何，检测模式同时输出判定。</param>
        /// <remarks>在 UI 线程借用已加载的离线图和位姿，绘制结束后释放本次计算产生的 Mat。</remarks>
        private void UpdateFusionView(LaserSectionFusion.EvaluationMode mode)
        {
            bool render = mode != LaserSectionFusion.EvaluationMode.PreviewSelection;
            bool inspecting = mode == LaserSectionFusion.EvaluationMode.Inspection;
            int segment = cutSetListBox?.SelectedIndex ?? -1;
            int parameter = selectPictureListBox?.SelectedIndex ?? -1;
            if (fusionRobotAndCamAngle == null) return;
            fusionRobotAndCamAngle.Text = "—";
            fusionRobotAndCamAngle.ToolTip = "当前选中相机的融合夹角，按该段的 Cam1 中心点数计算。";
            if (hWindowModel == null || set == null || segment < 0 || segment >= set.CutSets.Count) return;
            CutSet current = set.CutSets[segment];
            if (render)
            {
                Show2DWindow();
                hWindowModel.Clear();
                hWindowModel.infoLabel.Content = "";
            }
            if (!current.UseLaserSectionFusion || parameter < 0)
            {
                if (render) hWindowModel.infoLabel.Content = current.UseLaserSectionFusion
                    ? "请选择检测参数位置。" : "请先在检测段的公共参数中勾选“多相机融合”。";
                return;
            }

            int anchor = GetAlignedImageId(segment, 0, parameter);
            if (anchor < 0 || isAuto || isCorrectingRange)
            {
                if (render) hWindowModel.infoLabel.Content = "当前参数位置没有时间对齐的 Cam1 原图。";
                return;
            }
            Mat contour = null, region = inspecting ? new Mat() : null, rectangle = inspecting ? new Mat() : null;
            try
            {
                Stopwatch timer = inspecting ? Stopwatch.StartNew() : null;
                var result = EvaluateOfflineSection(current, segment, parameter, anchor, mode, out contour, ref region, ref rectangle);
                if (inspecting) runTimeLabel.Content = $"{timer.Elapsed.TotalMilliseconds:F3} ms";
                int selectedCamera = selectCamListBox.SelectedIndex;
                if (selectedCamera >= 0 && selectedCamera < result.CameraAngles.Length && result.CameraAngles[selectedCamera].HasValue)
                    fusionRobotAndCamAngle.Text = result.CameraAngles[selectedCamera].Value.ToString("F3", CultureInfo.CurrentCulture);
                var availableAngles = new List<string>();
                for (int camera = 0; camera < result.CameraAngles.Length; camera++)
                    if (result.CameraAngles[camera].HasValue)
                        availableAngles.Add($"Cam{camera + 1} {result.CameraAngles[camera]:F2}°");
                if (availableAngles.Count > 0)
                    fusionRobotAndCamAngle.ToolTip = $"使用 {current.LaserSectionCenterPointCount} 个中心点（含当前帧）\n"
                        + string.Join("　", availableAngles);
                else if (result.SkipReason != null)
                    fusionRobotAndCamAngle.ToolTip = result.SkipReason;
                if (render)
                {
                    if (result.Main >= 0 && LaserSectionFusion.GetSettings(current, result.Main, parameter) is ImageSet mainSettings)
                        ShowCorrectionRatios(mainSettings);
                    string previewStatus = null;
                    if (result.Inspected)
                    {
                        var offset = LaserSectionFusion.GetSectionDisplayOffset(current, true);
                        GlobalVarAndFunc.ShowImageData(current.ShowWidth, current.ShowHeight, current, result.PlotSettings,
                            contour, region, rectangle, result.Data, result.Verdict, ref hWindowModel, ref showing,
                            ref olockShow, offset.X, offset.Y);
                    }
                    else if (!inspecting && contour != null && !contour.Empty())
                    {
                        DrawFusionPreview(current, contour, result.SectionLine?.IsValid == true ? result.SectionLine : null,
                            result.PlotSettings.distBaseLineThre);
                        if (result.Neighbor >= 0)
                            previewStatus = result.BlendedCount > 0 ? $"双路配对点 {result.BlendedCount}/{contour.Rows}"
                                : "两路激光无配对点，显示两路有效点";
                    }

                    string sources = "";
                    if (result.Main >= 0)
                    {
                        string main = $"主相机 Cam{result.Main + 1} {result.Angle:F2}°";
                        if (result.Neighbor >= 0)
                            sources = $"{main} + 邻机 Cam{result.Neighbor + 1} {result.CameraAngles[result.Neighbor]:F2}°，基准线 Cam{result.BaseLineCamera + 1}";
                        else
                        {
                            string action = inspecting ? "单路截面投影检测" : "单路截面投影";
                            sources = result.Angle <= current.LaserSectionFusionAngle
                                ? $"{main} ≤ 阈值 {current.LaserSectionFusionAngle:G}°，{action}" : $"{main}，{action}";
                        }
                    }
                    if (previewStatus != null) sources += " ｜ " + previewStatus;
                    hWindowModel.infoLabel.Content = result.SkipReason == null
                        ? sources : string.IsNullOrEmpty(sources) ? result.SkipReason : sources + " ｜ " + result.SkipReason;
                }
                if (result.Neighbor >= 0 && result.ConfiguredBaseLine >= 0
                    && result.ConfiguredBaseLine != result.Main && result.ConfiguredBaseLine != result.Neighbor
                    && fusionWarnings.Add((current, parameter, result.Main, result.Neighbor, result.ConfiguredBaseLine)))
                {
                    MessageBox.Show(this,
                        $"参数位置 {parameter} 自动选中 Cam{result.Main + 1} 和 Cam{result.Neighbor + 1} 融合，"
                        + $"当前基准线设在 Cam{result.ConfiguredBaseLine + 1}。\n"
                        + $"该位置将尝试使用主相机 Cam{result.Main + 1} 的基准线框，请检查该框，或将基准线启用在融合相机中的一台。",
                        "涂胶融合基准线", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is KeyNotFoundException || ex is OpenCVException)
            {
                if (render) hWindowModel.infoLabel.Content = (inspecting ? "无法完成单帧检测：" : "无法预览融合截面：") + ex.Message;
            }
            finally
            {
                contour?.Dispose();
                region?.Dispose();
                rectangle?.Dispose();
            }
        }

        /// <summary>以灰色绘制单路或双路的截面投影点。有基准线时叠加蓝色基准线和黄色忽略高度线。</summary>
        /// <param name="cut">当前检测段，提供画布尺寸、毫米到像素的放大倍数和显示偏移。</param>
        /// <param name="contour">两列画布像素坐标的截面点，调用方需在绘制完成前保持有效。</param>
        /// <param name="line">已投影到截面的有效基准线。为空时只绘制点云。</param>
        /// <param name="ignoredHeight">基准线相机配置的忽略高度，单位为毫米，正值向图像上方偏移。</param>
        /// <remarks>在 UI 线程调用。将几何叠加到当前二维控件，绘制过程不读取检测判定。</remarks>
        private void DrawFusionPreview(CutSet cut, Mat contour, BaseLineResult line, double ignoredHeight)
        {
            int width = cut.ShowWidth * cut.scaleSize, height = cut.ShowHeight * cut.scaleSize;
            // 与正式融合结果页一样，叠加段偏移和原融合截面使用的附加偏移。
            var (x, y) = LaserSectionFusion.GetSectionDisplayOffset(cut, true);
            GlobalVarAndFunc.ShowImageData(cut.ShowWidth, cut.ShowHeight, cut, contour, ref hWindowModel, ref showing, ref olockShow, x, y);
            if (line == null) return;
            var baseline = GlobalVarAndFunc.CreateLinePoints(line.Vx, line.Vy, line.X, line.Y, width, height, 2 * x, 2 * y, 0);
            if (baseline.Count >= 2) hWindowModel.AddPolyline(baseline, Colors.Blue, 2);
            var ignoreLine = GlobalVarAndFunc.CreateLinePoints(line.Vx, line.Vy, line.X, line.Y, width, height, 2 * x, 2 * y,
                ignoredHeight * cut.scaleSize);
            if (ignoreLine.Count >= 2) hWindowModel.AddPolyline(ignoreLine, Colors.Yellow, 2);
        }
    }
}

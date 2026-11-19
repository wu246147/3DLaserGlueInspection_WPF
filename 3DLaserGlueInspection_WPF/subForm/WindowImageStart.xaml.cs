using System;
using System.Windows;
using System.Windows.Controls;
using OpenCvSharp;
using Wpf_Replace_halcon;

namespace _3DLaserGlueInspection.subForm
{
    /// <summary>
    /// 在参数设置窗口的既定车型、检测段、相机和数据集内，独立选择参数起点与实际图片起点。
    /// 以所选图片为锚点保存附近连续三点或五点，预览参考图片和坐标，磁盘保存由父窗口统一完成。
    /// </summary>
    /// <remarks>
    /// 必须作为 UI 线程模态窗口使用，避免浏览期间父窗口替换数据。
    /// 图像由父窗口持有；本窗口只生成显示位图，不释放借用的 Mat，也不修改检测参数。
    /// </remarks>
    public partial class WindowImageStart : System.Windows.Window
    {
        /// <summary>当前相机有效参数数量，决定参数 ID 的独立输入范围。</summary>
        private readonly int parameterCount;
        /// <summary>当前数据集实际图片数量，决定图片 ID 的独立输入范围。</summary>
        private readonly int imageCount;
        /// <summary>借用父窗口图像的只读提供器，返回值的所有权不转移。</summary>
        private readonly Func<int, Mat> imageProvider;
        /// <summary>按实际图片 ID 计算中心位姿的提供器，失败时抛出具有说明的异常。</summary>
        private readonly Func<int, PoseParameters> poseProvider;
        /// <summary>初始化输入框期间阻止提前访问尚未创建的预览控件。</summary>
        private bool initializing = true;
        /// <summary>重建参考列表时阻止选择事件重入，避免读到尚未完整生成的基准。</summary>
        private bool refreshingPreview;

        /// <summary>当前有效的多点基准，包含参考坐标和锚点索引；输入或坐标无效时为 null。</summary>
        public ImageStartReference Reference { get; private set; }
        /// <summary>当前选择的起点实际图片 ID；它与参数起点绑定，不随参考窗口的首尾调整而变化。</summary>
        public int ActualImageId { get; private set; }

        /// <summary>创建独立 ID 输入、三点或五点选择、参考坐标表及双图预览的起点设置窗口。</summary>
        /// <param name="scope">父窗口提供的车型、检测段和相机说明，不允许为空。</param>
        /// <param name="parameterCount">可用参数数量，必须大于零。</param>
        /// <param name="imageCount">实际图片数量，至少为三；三至四张数据自动选用三点。</param>
        /// <param name="parameterId">初始参数 ID，将限制在当前有效参数范围内。</param>
        /// <param name="imageId">初始实际图片 ID，将限制在当前实际序列范围内。</param>
        /// <param name="imageProvider">按实际 ID 借用图像的提供器，不允许为空；调用期间图像须保持有效。</param>
        /// <param name="poseProvider">按实际 ID 计算中心位姿的提供器，不允许为空；坐标单位为米。</param>
        /// <param name="sampleCount">初始参考点数，三表示三点，其他值使用默认五点；图片不足五张时自动使用三点。</param>
        /// <exception cref="ArgumentException">说明或提供器为空，或参数、图片数量不足。</exception>
        /// <remarks>不读写文件，不持有相机；所有提供器均同步在 UI 线程调用。</remarks>
        public WindowImageStart(string scope, int parameterCount, int imageCount, int parameterId, int imageId,
            Func<int, Mat> imageProvider, Func<int, PoseParameters> poseProvider, int sampleCount = 5)
        {
            if (scope == null || parameterCount <= 0 || imageCount < 3 || imageProvider == null || poseProvider == null)
                throw new ArgumentException("连续起点设置需要有效的车型范围、参数及至少三张实际图片。");
            this.parameterCount = parameterCount;
            this.imageCount = imageCount;
            this.imageProvider = imageProvider;
            this.poseProvider = poseProvider;
            InitializeComponent();
            scopeText.Text = scope;
            ((ComboBoxItem)sampleCountComboBox.Items[1]).IsEnabled = imageCount >= 5;
            sampleCountComboBox.SelectedIndex = sampleCount == 3 || imageCount < 5 ? 0 : 1;
            parameterIdTextBox.Text = Math.Max(0, Math.Min(parameterId, parameterCount - 1)).ToString();
            actualImageIdTextBox.Text = Math.Max(0, Math.Min(imageId, imageCount - 1)).ToString();
            initializing = false;
            RefreshPreview();
        }

        /// <summary>输入任一 ID 后重新检查两个独立范围，并更新图像和待应用的对应关系。</summary>
        /// <param name="sender">发生文本变化的输入框，不依赖其具体实例。</param>
        /// <param name="e">文本变化事件，不修改事件标记。</param>
        private void selectionTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!initializing) RefreshPreview();
        }

        /// <summary>切换三点或五点参考范围，重建坐标表并保留独立选定的参数和图片起点。</summary>
        /// <param name="sender">参考点数选择框，不读取其具体实例。</param>
        /// <param name="e">选择变化事件，不修改事件标记。</param>
        private void sampleCountComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!initializing) RefreshPreview();
        }

        /// <summary>切换参考图片预览，不更改起点锚点或参数 ID。</summary>
        /// <param name="sender">参考坐标列表，不读取其具体实例。</param>
        /// <param name="e">选择变化事件，不修改事件标记。</param>
        private void referencePointsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!initializing && !refreshingPreview) RefreshReferencePreview();
        }

        /// <summary>仅将实际图片选择向前移动一张，不改变起点参数 ID。</summary>
        /// <param name="sender">上一张按钮，不读取其状态。</param>
        /// <param name="e">点击事件，不修改事件标记。</param>
        private void previousImageButton_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(actualImageIdTextBox.Text, out int id) && id > 0)
                actualImageIdTextBox.Text = (id - 1).ToString();
        }

        /// <summary>仅将实际图片选择向后移动一张，不改变起点参数 ID。</summary>
        /// <param name="sender">下一张按钮，不读取其状态。</param>
        /// <param name="e">点击事件，不修改事件标记。</param>
        private void nextImageButton_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(actualImageIdTextBox.Text, out int id) && id >= 0 && id < imageCount - 1)
                actualImageIdTextBox.Text = (id + 1).ToString();
        }

        /// <summary>
        /// 校验独立的参数及图片选择，围绕起点读取连续三点或五点并明确保存锚点索引。
        /// 靠近数据首尾时移动参考窗口以取得足够点数，所选起点实际 ID 保持不变。
        /// </summary>
        /// <remarks>仅更新弹窗；提供器异常显示实际原因，任何无效参考点都会阻止应用，不沿用旧基准。</remarks>
        private void RefreshPreview()
        {
            if (refreshingPreview) return;
            refreshingPreview = true;
            Reference = null;
            applyButton.IsEnabled = false;
            previousImagePreview.SetImageSource(null);
            startImagePreview.SetImageSource(null);
            referencePointsGrid.Items.Clear();
            previousPoseText.Text = startPoseText.Text = rangeText.Text = string.Empty;
            try
            {
                if (!int.TryParse(parameterIdTextBox.Text, out int parameterId) || parameterId < 0 || parameterId >= parameterCount)
                {
                    bindingText.Text = $"参数 ID 必须为 0～{parameterCount - 1} 的整数。";
                    return;
                }
                if (!int.TryParse(actualImageIdTextBox.Text, out int imageId) || imageId < 0 || imageId >= imageCount)
                {
                    bindingText.Text = $"实际图片 ID 必须为 0～{imageCount - 1} 的整数。";
                    return;
                }
                int pointCount = sampleCountComboBox.SelectedIndex == 0 ? 3 : 5;
                if (imageCount < pointCount)
                {
                    bindingText.Text = $"当前数据不足 {pointCount} 张连续图片，请选择三点或加载更多数据。";
                    return;
                }
                int firstImageId = Math.Max(0, Math.Min(imageId - pointCount / 2, imageCount - pointCount));
                var samples = new ImageStartPoint[pointCount];
                for (int index = 0; index < pointCount; index++)
                {
                    int actualId = firstImageId + index;
                    Mat image = imageProvider(actualId);
                    if (image == null || image.IsDisposed || image.Empty())
                        throw new InvalidOperationException($"参考图片 {actualId} 为空，无法应用。");
                    PoseParameters pose = poseProvider(actualId);
                    if (pose == null) throw new InvalidOperationException($"参考图片 {actualId} 没有有效中心坐标。");
                    samples[index] = new ImageStartPoint(pose.x, pose.y, pose.z);
                    int relative = actualId - imageId;
                    string role = relative == 0 ? $"起点（参数 {parameterId}）"
                        : relative < 0 ? $"起点前 {-relative} 张" : $"起点后 {relative} 张";
                    referencePointsGrid.Items.Add(Tuple.Create(actualId, role,
                        (pose.x * 1000).ToString("F3"), (pose.y * 1000).ToString("F3"), (pose.z * 1000).ToString("F3")));
                }
                int anchorIndex = imageId - firstImageId;
                ImageStartPoint previous = samples[Math.Max(0, anchorIndex - 1)], anchor = samples[anchorIndex];
                var reference = new ImageStartReference
                {
                    ParameterId = parameterId, Samples = samples, AnchorIndex = anchorIndex,
                    PreviousX = previous.X, PreviousY = previous.Y, PreviousZ = previous.Z,
                    StartX = anchor.X, StartY = anchor.Y, StartZ = anchor.Z
                };
                if (!reference.IsValid)
                    throw new InvalidOperationException("参考坐标无效或相邻点重合，无法建立连续起点轨迹。");
                startImagePreview.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(imageProvider(imageId)));
                startPoseText.Text = $"图片 {imageId}　X={anchor.X * 1000:F3}，Y={anchor.Y * 1000:F3}，Z={anchor.Z * 1000:F3} mm";
                rangeText.Text = $"参考图片：{firstImageId}～{firstImageId + pointCount - 1}，共 {pointCount} 点；起点在第 {anchorIndex + 1} 点。整组轨迹匹配后确认起点。";
                bindingText.Text = $"将参数 {parameterId} 绑定到实际图片 {imageId}，保存连续 {pointCount} 点作为本相机、本检测段的定位基准。";
                Reference = reference;
                ActualImageId = imageId;
                referencePointsGrid.SelectedIndex = Math.Max(0, anchorIndex - 1);
                applyButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                Reference = null;
                bindingText.Text = "无法设置起点：" + ex.Message;
            }
            finally
            {
                refreshingPreview = false;
            }
            if (Reference != null) RefreshReferencePreview();
        }

        /// <summary>显示参考列表中选中图片的原图与中心坐标，支持检查整组采样而不改变起点选择。</summary>
        /// <remarks>图像只借用；显示失败时清除可应用基准并展示错误，避免预览与保存内容不一致。</remarks>
        private void RefreshReferencePreview()
        {
            if (Reference == null || !(referencePointsGrid.SelectedItem is Tuple<int, string, string, string, string> row)) return;
            try
            {
                previousImagePreview.SetImageSource(GlobalVarAndFunc.ConvertMatToBitmapImage(imageProvider(row.Item1)));
                referenceImageGroup.Header = $"参考图片 {row.Item1} · {row.Item2}";
                previousPoseText.Text = $"X={row.Item3}，Y={row.Item4}，Z={row.Item5} mm";
            }
            catch (Exception ex)
            {
                previousImagePreview.SetImageSource(null);
                Reference = null;
                applyButton.IsEnabled = false;
                bindingText.Text = "参考图片预览失败：" + ex.Message;
            }
        }


        /// <summary>重新验证当前输入，成功后返回对应关系并关闭模态窗口。</summary>
        /// <param name="sender">应用按钮，不读取其状态。</param>
        /// <param name="e">点击事件，不修改事件标记。</param>
        /// <remarks>不保存文件；父窗口负责应用基准并标记未保存。</remarks>
        private void applyButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshPreview();
            if (Reference != null) DialogResult = true;
        }
    }
}

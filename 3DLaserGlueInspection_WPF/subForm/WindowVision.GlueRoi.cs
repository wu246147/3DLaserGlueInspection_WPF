using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf_Replace_halcon;
using Res = _3DLaserGlueInspection.Resources.LanguageDict;

namespace _3DLaserGlueInspection.subForm
{
    /// <summary>
    /// 视觉参数窗口的独立涂胶 ROI 原图编辑逻辑，负责蓝框显示、保存、初始化及跨图片复制。
    /// 配置属于当前 ImageSet，显示开关只属于窗口；所有控件和框操作均须在 UI 线程执行。
    /// 图像由窗口原有集合持有，本部分不创建或释放图像资源。
    /// </summary>
    public partial class WindowVision
    {
        /// <summary>蓝框在原图控件中的唯一标识，与原裁剪框和基准框分离。</summary>
        private const string GlueRoiId = "glueDetectionRegion";

        /// <summary>初始化蓝框的复制及重置菜单；由窗口构造函数在控件创建后调用一次。</summary>
        /// <remarks>只注册 UI 事件，不改变检测配置；控件随窗口释放，无跨窗口事件订阅。</remarks>
        private void InitializeGlueRoiControls()
        {
            useGlueRoiCheck.ContextMenu = new ContextMenu();
            useGlueRoiCheck.ContextMenu.Opened += GlueRoiCopyMenu_Opened;
            showGlueRoiCheck.ContextMenu = new ContextMenu();
            var reset = new MenuItem { Header = Res.ResetGlueRoi, Foreground = Brushes.Black };
            reset.Click += ResetGlueRoi_Click;
            showGlueRoiCheck.ContextMenu.Items.Add(reset);
        }

        /// <summary>按现有图片范围复制菜单提供独立涂胶开关和蓝框的整体复制。</summary>
        /// <param name="sender">当前打开的 WPF 右键菜单。</param>
        /// <param name="e">菜单打开事件，不修改事件状态。</param>
        private void GlueRoiCopyMenu_Opened(object sender, RoutedEventArgs e)
        {
            SaveGlueRoiRegion();
            CreateRightClickMenu((ContextMenu)sender, CopyGlueRoi);
        }

        /// <summary>将独立涂胶配置复制到目标图片，独立复制蓝框以避免跨帧共享拖动状态。</summary>
        /// <param name="target">接收启用状态、蓝框及示教尺寸的目标图片参数，不允许为空。</param>
        /// <param name="source">提供配置的源图片参数，不允许为空；不会被修改。</param>
        /// <remarks>与现有复制回调一致，第一个参数为目标；仅在 UI 线程调用，不写入磁盘。</remarks>
        private void CopyGlueRoi(ImageSet target, ImageSet source)
        {
            target.isUseGlueRoi = source.isUseGlueRoi;
            target.glueRoiRegion = Vision.CloneBaseLineRegion(source.glueRoiRegion);
            target.glueRoiImageWidth = source.glueRoiImageWidth;
            target.glueRoiImageHeight = source.glueRoiImageHeight;
            isAlter = true;
        }

        /// <summary>保存或关闭独立检测开关；首次启用时初始化蓝框，不改变框的显示开关。</summary>
        /// <param name="sender">触发勾选变化的启用复选框。</param>
        /// <param name="e">勾选或取消事件；不修改事件状态。</param>
        /// <remarks>参数回填期间由原有订阅管理解除本事件，避免将新图片状态写入上一张图片。</remarks>
        private void GlueRoiEnabledChanged(object sender, RoutedEventArgs e)
        {
            if (imageSet == null || isCorrectingRange) return;
            SaveGlueRoiRegion();
            imageSet.isUseGlueRoi = useGlueRoiCheck.IsChecked == true;
            if (imageSet.isUseGlueRoi) EnsureGlueRoiRegion();
            isAlter = true;
            RefreshGlueRoiRegion();
        }

        /// <summary>只切换蓝框可见性；显示时切到原图，隐藏前保存当前蓝框，不改变检测启用状态。</summary>
        /// <param name="sender">显示独立涂胶 ROI 的复选框。</param>
        /// <param name="e">勾选或取消事件；不修改事件状态。</param>
        private void ShowGlueRoi_Checked(object sender, RoutedEventArgs e)
        {
            if (hWindowModel == null || imageSet == null || isCorrectingRange) return;
            if (showGlueRoiCheck.IsChecked == true)
            {
                if (hImage == null || hImage.IsDisposed || hImage.Empty()) return;
                EnsureGlueRoiRegion();
                if (showImageComboBox.SelectedIndex != 0) showImageComboBox.SelectedIndex = 0;
            }
            else SaveGlueRoiRegion();
            RefreshGlueRoiRegion();
        }

        /// <summary>将蓝框重置到当前有效提取范围，用于原图尺寸或原裁剪范围改变后的重新示教。</summary>
        /// <param name="sender">显示复选框右键菜单中的重置项。</param>
        /// <param name="e">菜单单击事件，不修改事件状态。</param>
        /// <remarks>只修改当前图片参数并标记待保存，不自动启用独立检测。</remarks>
        private void ResetGlueRoi_Click(object sender, RoutedEventArgs e)
        {
            if (isCorrectingRange || imageSet == null) return;
            EnsureGlueRoiRegion(true);
            showGlueRoiCheck.IsChecked = true;
            showImageComboBox.SelectedIndex = 0;
            RefreshGlueRoiRegion();
        }

        /// <summary>首次示教或显式重置时，用原裁剪矩形的实际像素范围创建不可旋转的蓝框。</summary>
        /// <param name="reset">true 表示覆盖已有蓝框；false 保留已有框，即使原图尺寸变化也要求显式重置。</param>
        /// <remarks>没有原图时不初始化；不改变检测启用状态。仅在 UI 线程调用，修改当前参数并标记待保存。</remarks>
        private void EnsureGlueRoiRegion(bool reset = false)
        {
            if (imageSet == null || hImage == null || hImage.IsDisposed || hImage.Empty()
                || (!reset && imageSet.glueRoiRegion != null)) return;
            int left = 0, top = 0, width = hImage.Cols, height = hImage.Rows;
            if (imageSet.启用裁剪)
            {
                if (!SizeCorrectionMatrix.IsFinite(imageSet.LeftX) || !SizeCorrectionMatrix.IsFinite(imageSet.RightX)
                    || !SizeCorrectionMatrix.IsFinite(imageSet.TopY) || !SizeCorrectionMatrix.IsFinite(imageSet.DownY)
                    || imageSet.LeftX < 0 || imageSet.TopY < 0 || imageSet.RightX > 1 || imageSet.DownY > 1
                    || imageSet.RightX <= imageSet.LeftX || imageSet.DownY <= imageSet.TopY) return;
                left = (int)(imageSet.LeftX * width);
                top = (int)(imageSet.TopY * height);
                width = (int)((imageSet.RightX - imageSet.LeftX) * hImage.Cols);
                height = (int)((imageSet.DownY - imageSet.TopY) * hImage.Rows);
            }
            if (width <= 0 || height <= 0) return;
            imageSet.glueRoiRegion = new RectData
            {
                Id = GlueRoiId, X = left, Y = top, Width = width, Height = height,
                Angle = 0, IsRotatable = false, IsDraggable = true, StrokeColor = Colors.Blue
            };
            imageSet.glueRoiImageWidth = hImage.Cols;
            imageSet.glueRoiImageHeight = hImage.Rows;
            isAlter = true;
        }

        /// <summary>将当前原图控件中的蓝框复制回当前图片，保持原图像素坐标且强制禁止旋转。</summary>
        /// <remarks>切换图片前、保存及鼠标释放时调用；无显示框时保留配置。尺寸变化后须先显式重置框。</remarks>
        private void SaveGlueRoiRegion()
        {
            if (imageSet == null || hImage == null || hImage.IsDisposed || hImage.Empty()
                || !hWindowModel.RectExists(GlueRoiId)) return;
            RectData rect = hWindowModel.GetRectData(GlueRoiId);
            RectData previous = imageSet.glueRoiRegion;
            if (previous == null || rect.X != previous.X || rect.Y != previous.Y
                || rect.Width != previous.Width || rect.Height != previous.Height || previous.Angle != 0)
                isAlter = true;
            imageSet.glueRoiRegion = Vision.CloneBaseLineRegion(rect);
            imageSet.glueRoiRegion.Angle = 0;
            imageSet.glueRoiRegion.IsRotatable = false;
            imageSet.glueRoiRegion.StrokeColor = Colors.Blue;
        }

        /// <summary>仅在原图视图显示蓝框；原图尺寸不匹配时隐藏旧框，避免将旧坐标误存为重新示教。</summary>
        /// <remarks>不改变启用状态或示教尺寸。通过 AddRect 创建轴对齐框，且显式关闭其旋转能力。</remarks>
        private void RefreshGlueRoiRegion()
        {
            hWindowModel.RemoveRect(GlueRoiId);
            if (showGlueRoiCheck.IsChecked != true || showImageComboBox.SelectedIndex != 0
                || imageSet == null || hImage == null || hImage.IsDisposed || hImage.Empty()) return;
            EnsureGlueRoiRegion();
            RectData region = imageSet.glueRoiRegion;
            if (region == null || imageSet.glueRoiImageWidth != hImage.Cols || imageSet.glueRoiImageHeight != hImage.Rows
                || !SizeCorrectionMatrix.IsFinite(region.X) || !SizeCorrectionMatrix.IsFinite(region.Y)
                || !SizeCorrectionMatrix.IsFinite(region.Width) || !SizeCorrectionMatrix.IsFinite(region.Height)
                || region.Width <= 0 || region.Height <= 0) return;
            hWindowModel.AddRect(GlueRoiId, region.X, region.Y, region.Width, region.Height, true, Colors.Blue);
            hWindowModel.GetRectData(GlueRoiId).IsRotatable = false;
        }
    }
}

using System;
using System.Collections.Generic;
using OpenCvSharp;
using Wpf_Replace_halcon;
using _3DLaserGlueInspection.subForm;

namespace _3DLaserGlueInspection
{
    /// <summary>
    /// 保存一帧完整激光轮廓中属于独立涂胶 ROI 的点索引，将原图示教范围与物理轮廓关联。
    /// 创建时只扣除相机偏移判断原图位置，选择时复制对应物理点且保留坐标、顺序和单位。
    /// </summary>
    /// <remarks>
    /// 本对象不持有 Mat 或其他非托管资源，创建后不可变，可重复用于同一帧尺寸矫正试算。
    /// 输入轮廓必须与创建时的像素点逐行对应，不能先去噪、排序或删点；不可跨帧复用。
    /// Error 非空表示配置或点集无效，调用方应报告检测失败，禁止退回完整轮廓。
    /// </remarks>
    public sealed class ImageGlueRoiSelection
    {
        /// <summary>属于蓝色 ROI 的原始点行号，保持提取顺序。</summary>
        private readonly int[] indices;
        /// <summary>创建时完整像素轮廓的行数，用于防止对去噪后的点集应用索引。</summary>
        private readonly int sourceCount;
        /// <summary>配置、原图尺寸或有效点不足的中文原因；空值表示筛选有效。</summary>
        public string Error { get; }

        /// <summary>保存筛选索引及验证结果；数组由工厂独占，构造后不再修改。</summary>
        /// <param name="indices">工厂新建的有效点行号数组，允许为空数组，不允许为空引用。</param>
        /// <param name="sourceCount">完整像素轮廓行数，必须为非负数。</param>
        /// <param name="error">失败原因；有效筛选传入空值。</param>
        private ImageGlueRoiSelection(int[] indices, int sourceCount, string error)
        {
            this.indices = indices;
            this.sourceCount = sourceCount;
            Error = error;
        }

        /// <summary>
        /// 在轮廓提取完成后按原图矩形记录点索引，校验示教尺寸、可提取范围及有效点数。
        /// 不修改输入、配置或坐标，不重新提取轮廓；未启用时不分配筛选对象。
        /// </summary>
        /// <param name="pixels">包含相机偏移及原裁剪偏移的完整像素轮廓，格式为 N×2 的 CV_64FC1。</param>
        /// <param name="camera">当前相机参数，仅使用 OffsetX、OffsetY 还原当前原图坐标，不允许为空。</param>
        /// <param name="frame">当前图片配置，包含启用状态、蓝框及其示教原图尺寸，不允许为空。</param>
        /// <param name="imageWidth">当前原图宽度，单位为像素，必须大于零。</param>
        /// <param name="imageHeight">当前原图高度，单位为像素，必须大于零。</param>
        /// <returns>关闭功能时返回空值；启用时返回筛选结果，失败原因保存在 Error 中。</returns>
        /// <remarks>调用期间图像参数及输入点集不得被其他线程修改；结果只适用于当前帧的对应轮廓。</remarks>
        public static ImageGlueRoiSelection Create(Mat pixels, CamParam camera, ImageSet frame, int imageWidth, int imageHeight)
        {
            if (!frame.isUseGlueRoi) return null;
            string error = ValidateRegion(frame, imageWidth, imageHeight);
            if (error == null && (pixels == null || pixels.Empty() || pixels.Cols != 2 || pixels.Type() != MatType.CV_64FC1 || camera == null))
                error = "独立涂胶检测 ROI 缺少有效的原图轮廓点或相机参数。";
            var selected = new List<int>();
            if (error == null)
            {
                RectData region = frame.glueRoiRegion;
                for (int i = 0; i < pixels.Rows; i++)
                {
                    // 原裁剪偏移已在提取时加回；此处只扣相机偏移，禁止再次扣原裁剪偏移。
                    double x = pixels.At<double>(i, 0) - camera.OffsetX;
                    double y = pixels.At<double>(i, 1) - camera.OffsetY;
                    if (x >= region.X && x <= region.X + region.Width && y >= region.Y && y <= region.Y + region.Height)
                        selected.Add(i);
                }
                if (selected.Count < 2) error = "独立涂胶检测 ROI 内有效轮廓点不足，请调整蓝色框。";
            }
            return new ImageGlueRoiSelection(selected.ToArray(), pixels == null ? 0 : pixels.Rows, error);
        }

        /// <summary>验证蓝框为当前原图中的轴对齐矩形，且完整落在原有轮廓提取范围内。</summary>
        /// <param name="frame">包含蓝框和原有裁剪范围的当前图片参数，不允许为空。</param>
        /// <param name="width">当前原图宽度，单位为像素。</param>
        /// <param name="height">当前原图高度，单位为像素。</param>
        /// <returns>有效时返回空值，否则返回需要重新示教或修正配置的中文原因。</returns>
        public static string ValidateRegion(ImageSet frame, int width, int height)
        {
            RectData region = frame.glueRoiRegion;
            if (width <= 0 || height <= 0 || frame.glueRoiImageWidth != width || frame.glueRoiImageHeight != height)
                return "独立涂胶检测 ROI 未设置或原图尺寸已改变，请重新设置蓝色框。";
            if (region == null || !SizeCorrectionMatrix.IsFinite(region.X) || !SizeCorrectionMatrix.IsFinite(region.Y)
                || !SizeCorrectionMatrix.IsFinite(region.Width) || !SizeCorrectionMatrix.IsFinite(region.Height)
                || region.Width <= 0 || region.Height <= 0 || region.Angle != 0)
                return "独立涂胶检测 ROI 无效，必须为不可旋转的有效矩形。";
            double left = 0, top = 0, right = width, bottom = height;
            if (frame.启用裁剪)
            {
                if (!SizeCorrectionMatrix.IsFinite(frame.LeftX) || !SizeCorrectionMatrix.IsFinite(frame.RightX)
                    || !SizeCorrectionMatrix.IsFinite(frame.TopY) || !SizeCorrectionMatrix.IsFinite(frame.DownY)
                    || frame.LeftX < 0 || frame.TopY < 0 || frame.RightX > 1 || frame.DownY > 1
                    || frame.RightX <= frame.LeftX || frame.DownY <= frame.TopY)
                    return "原有裁剪范围无效，无法使用独立涂胶检测 ROI。";
                left = (int)(frame.LeftX * width);
                top = (int)(frame.TopY * height);
                right = left + (int)((frame.RightX - frame.LeftX) * width);
                bottom = top + (int)((frame.DownY - frame.TopY) * height);
            }
            // 浮点拖动允许极小舍入误差，但不能静默扩大有效提取范围。
            if (region.X < left - 1e-6 || region.Y < top - 1e-6
                || region.X + region.Width > right + 1e-6 || region.Y + region.Height > bottom + 1e-6)
                return "独立涂胶检测 ROI 超出当前轮廓提取范围，请调整蓝色框或原有裁剪范围。";
            return null;
        }

        /// <summary>按原图点索引复制对应的物理轮廓，保留原坐标、单位和提取顺序。</summary>
        /// <param name="points">与创建时像素点逐行对应的 N×2 CV_64FC1 轮廓，允许已做角度和尺寸矫正，禁止先去噪或删点。</param>
        /// <returns>独立分配的 ROI 内轮廓；调用方负责释放，不影响输入点集。</returns>
        /// <exception cref="InvalidOperationException">筛选无效，或输入格式、行数与原始轮廓不一致。</exception>
        /// <remarks>不修改共享状态；调用期间输入 Mat 不得被并发修改或释放。</remarks>
        public Mat Select(Mat points)
        {
            if (Error != null) throw new InvalidOperationException(Error);
            if (points == null || points.Rows != sourceCount || points.Cols != 2 || points.Type() != MatType.CV_64FC1)
                throw new InvalidOperationException("独立涂胶检测 ROI 的像素轮廓与物理轮廓未对齐。请使用去噪前的完整轮廓。");
            Mat selected = new Mat(indices.Length, 2, MatType.CV_64FC1);
            try
            {
                for (int i = 0; i < indices.Length; i++)
                {
                    selected.At<double>(i, 0) = points.At<double>(indices[i], 0);
                    selected.At<double>(i, 1) = points.At<double>(indices[i], 1);
                }
                return selected;
            }
            catch
            {
                selected.Dispose();
                throw;
            }
        }
    }
}

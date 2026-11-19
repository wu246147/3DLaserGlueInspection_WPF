using System;

namespace _3DLaserGlueInspection
{
    /// <summary>
    /// 表示一张实际图片的中心三维位置，用作连续起点轨迹的采样值。
    /// 三个坐标均以米为单位，必须来自同一相机、相同手眼类型及相同基座或工具坐标系。
    /// </summary>
    /// <remarks>值类型不持有原生资源，复制时三个坐标独立；默认零值是合法原点，无效采样应显式使用 NaN。</remarks>
    [Serializable]
    public struct ImageStartPoint
    {
        /// <summary>图片中心 X 坐标，单位米。</summary>
        public double X;
        /// <summary>图片中心 Y 坐标，单位米。</summary>
        public double Y;
        /// <summary>图片中心 Z 坐标，单位米。</summary>
        public double Z;

        /// <summary>创建一个米制中心位置；允许暂存无效数值，由匹配器负责拒绝。</summary>
        /// <param name="x">中心 X 坐标，单位米。</param>
        /// <param name="y">中心 Y 坐标，单位米。</param>
        /// <param name="z">中心 Z 坐标，单位米。</param>
        public ImageStartPoint(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        /// <summary>三个坐标是否均为有限值；NaN 或无穷表示该图片没有可用中心坐标。</summary>
        public bool IsFinite => !double.IsNaN(X) && !double.IsInfinity(X)
            && !double.IsNaN(Y) && !double.IsInfinity(Y) && !double.IsNaN(Z) && !double.IsInfinity(Z);
    }

    /// <summary>
    /// 保存单相机、单检测段的起点参数 ID、连续三点或五点轨迹以及起点在轨迹中的锚点位置。
    /// 旧配置只有 A/B 坐标时保留双点判定；新配置通过 Samples 和 AnchorIndex 明确多点对应关系。
    /// </summary>
    /// <remarks>
    /// 坐标单位与机器人位姿一致，为米；眼在手上使用基座坐标，眼在手外及七轴使用工具坐标。
    /// 此类型仅保存值，不持有图像或矩阵，不保存任何数据集的临时 ID 偏移。
    /// 配置在 UI 线程修改；后台检测使用独立副本，运行期间不得并发修改同一实例。
    /// </remarks>
    [Serializable]
    public sealed class ImageStartReference
    {
        /// <summary>参考起点对应的参数 ID，从零开始，须小于当前相机的参数数量。</summary>
        public int ParameterId;
        /// <summary>设置基准时的手眼类型数值，用于拒绝不同坐标定义之间的匹配。</summary>
        public int HandEyeType;
        /// <summary>旧双点模式的 A 点 X 坐标，单位米；多点模式保留兼容值，以 Samples 为准。</summary>
        public double PreviousX;
        /// <summary>旧双点模式的 A 点 Y 坐标，单位米；多点模式以 Samples 为准。</summary>
        public double PreviousY;
        /// <summary>旧双点模式的 A 点 Z 坐标，单位米；多点模式以 Samples 为准。</summary>
        public double PreviousZ;
        /// <summary>起点图片 B 的中心 X 坐标，单位米。</summary>
        public double StartX;
        /// <summary>起点图片 B 的中心 Y 坐标，单位米。</summary>
        public double StartY;
        /// <summary>起点图片 B 的中心 Z 坐标，单位米。</summary>
        public double StartZ;

        /// <summary>按实际采集顺序保存的连续三点或五点；null 专门表示兼容旧双点配置，空数组视为损坏配置。</summary>
        public ImageStartPoint[] Samples;
        /// <summary>Samples 中对应 ParameterId 的起点索引，范围为零至点数减一；靠近数据首尾时可不居中。</summary>
        public int AnchorIndex;
        /// <summary>是否显式保存多点轨迹；即使数组内容损坏，也不会降级为宽松的旧双点匹配。</summary>
        public bool UsesSequenceMatching => Samples != null;

        /// <summary>检查参数 ID、轨迹点数、锚点索引及相邻位置；旧双点配置检查有限且可区分的 A/B 坐标。</summary>
        public bool IsValid
        {
            get
            {
                if (ParameterId < 0) return false;
                if (UsesSequenceMatching)
                {
                    if ((Samples.Length != 3 && Samples.Length != 5) || AnchorIndex < 0 || AnchorIndex >= Samples.Length) return false;
                    for (int index = 0; index < Samples.Length; index++)
                    {
                        if (!Samples[index].IsFinite) return false;
                        if (index == 0) continue;
                        double sx = Samples[index].X - Samples[index - 1].X;
                        double sy = Samples[index].Y - Samples[index - 1].Y;
                        double sz = Samples[index].Z - Samples[index - 1].Z;
                        double distanceSquared = sx * sx + sy * sy + sz * sz;
                        if (!IsFinite(distanceSquared) || distanceSquared <= 1e-24) return false;
                    }
                    return true;
                }
                double dx = StartX - PreviousX, dy = StartY - PreviousY, dz = StartZ - PreviousZ;
                double squaredLength = dx * dx + dy * dy + dz * dz;
                return ParameterId >= 0 && IsFinite(PreviousX) && IsFinite(PreviousY) && IsFinite(PreviousZ)
                    && IsFinite(StartX) && IsFinite(StartY) && IsFinite(StartZ)
                    && IsFinite(squaredLength) && squaredLength > 1e-24;
            }
        }

        /// <summary>
        /// 为旧双点配置判断位置是否已沿 A→B 越过 A，且横向距离不大于 A/B 间距。
        /// A 不属于起点区间，B 属于；越过 B 后不限制纵向距离，按采集顺序取首个有效候选。
        /// </summary>
        /// <param name="x">待匹配中心 X 坐标，单位米，须与参考坐标处于同一坐标系。</param>
        /// <param name="y">待匹配中心 Y 坐标，单位米，须为有限值。</param>
        /// <param name="z">待匹配中心 Z 坐标，单位米，须为有限值。</param>
        /// <returns>基准和输入有效且满足方向、横向范围时为 true；无效值或尚未越过 A 时为 false。</returns>
        /// <remarks>不修改实例、不分配原生资源；允许多个线程只读调用。</remarks>
        public bool IsStartCandidate(double x, double y, double z)
        {
            if (UsesSequenceMatching || !IsValid || !IsFinite(x) || !IsFinite(y) || !IsFinite(z)) return false;
            double dx = StartX - PreviousX, dy = StartY - PreviousY, dz = StartZ - PreviousZ;
            double px = x - PreviousX, py = y - PreviousY, pz = z - PreviousZ;
            double lengthSquared = dx * dx + dy * dy + dz * dz;
            double projection = px * dx + py * dy + pz * dz;
            // 使用相对数值容差排除 A 本身；不引入额外的业务距离阈值。
            if (!IsFinite(projection) || projection <= lengthSquared * 1e-12) return false;
            double lateralX = px - projection / lengthSquared * dx;
            double lateralY = py - projection / lengthSquared * dy;
            double lateralZ = pz - projection / lengthSquared * dz;
            double lateralSquared = lateralX * lateralX + lateralY * lateralY + lateralZ * lateralZ;
            return IsFinite(lateralSquared) && lateralSquared <= lengthSquared * (1 + 1e-12);
        }

        /// <summary>复制参考标量并深复制轨迹数组，使检测快照或检测段副本不共享可变起点配置。</summary>
        /// <returns>不持有外部资源、可独立修改的新基准实例。</returns>
        public ImageStartReference Clone()
        {
            var clone = (ImageStartReference)MemberwiseClone();
            clone.Samples = Samples == null ? null : (ImageStartPoint[])Samples.Clone();
            return clone;
        }

        /// <summary>检查坐标或计算中间值是否为可参与几何运算的有限数。</summary>
        /// <param name="value">待检查的双精度数值，单位随调用上下文。</param>
        /// <returns>既非 NaN 也非正负无穷时为 true。</returns>
        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    /// <summary>
    /// 对同一相机、同一检测段的实际中心位置执行三帧或五帧滑动窗口匹配。
    /// 将实际点投影到固定坐标系中的参考折线，检查横向误差、前进方向和窗口覆盖范围，允许软触发造成步长不均。
    /// 连续同位置图片合并为位置组；轨迹候选近似时按固定顺序选帧，进入起点邻域后可自动采用最近有效位置。
    /// </summary>
    /// <remarks>
    /// 每次采集创建一个实例并由处理该相机的单一线程顺序调用；不支持并发修改。
    /// 构造时复制参考值，环形缓冲仅保存三点或五点，不持有图片或原生矩阵，逐帧不分配集合。
    /// 正常轨迹确认观察两个后续采样；邻域自动选择观察两个有效前进位置，或确认持续停留在起点。
    /// 段末对已进入起点区间的有效候选完成选择；缺失坐标、横向远离或明确反向的数据不会伪造对应关系。
    /// </remarks>
    public sealed class ImageStartSequenceMatcher
    {
        /// <summary>参考轨迹的独立副本，创建后不再修改。</summary>
        private readonly ImageStartPoint[] reference;
        /// <summary>参考各相邻点的位移长度，单位米。</summary>
        private readonly double[] referenceSteps;
        /// <summary>参考各点沿折线的累计距离，首项为零，单位米；用于跨不同采样间距比较运动进度。</summary>
        private readonly double[] referencePositions;
        /// <summary>参考相邻间距的中位数，作为匹配容差的尺度，单位米。</summary>
        private readonly double spacing;
        /// <summary>起点在参考轨迹中的索引，与参数 ID 对应。</summary>
        private readonly int anchorIndex;
        /// <summary>实际采样的固定容量环形缓冲。</summary>
        private readonly ImageStartPoint[] window;
        /// <summary>与窗口一一对应的位置组编号，采用该连续位置组首张实际图片 ID，禁止跨无效位姿或 ID 缺口合并。</summary>
        private readonly int[] windowPositionRuns;
        /// <summary>当前连续位置组首张图片 ID，-1 表示尚无有效坐标；组内所有点都须接近固定的组首坐标。</summary>
        private int positionRunStart = -1;
        /// <summary>当前连续位置组的固定首点坐标，单位米；不逐帧移动，避免缓慢运动被链式合并成停留。</summary>
        private ImageStartPoint positionRunOrigin;
        /// <summary>环形缓冲下一次写入位置，填满时也表示最旧点的位置。</summary>
        private int nextSlot;
        /// <summary>缓冲中已收到的连续图片数，最多为参考点数。</summary>
        private int windowCount;
        /// <summary>最近输入的实际图片 ID，初始为 -1。</summary>
        private int lastImageId = -1;
        /// <summary>最优候选窗口结束时的实际图片 ID，初始为 -1。</summary>
        private int bestWindowEnd = -1;
        /// <summary>最优位置组的首张实际图片 ID，初始为 -1；可以早于完成轨迹验证的窗口，但属于连续同位置采样。</summary>
        private int bestImageId = -1;
        /// <summary>另一位置组的首张实际图片 ID，初始为 -1；同一位置组中的重复图片不参与竞争。</summary>
        private int secondImageId = -1;
        /// <summary>最优位置组观测到的最小综合误差，单位米；组内点与组首相差不超过参考典型间距的百分之一。</summary>
        private double bestError = double.PositiveInfinity;
        /// <summary>另一位置组的次优综合误差，单位米，用于拒绝不同空间位置难以区分的情况。</summary>
        private double secondError = double.PositiveInfinity;
        /// <summary>最优候选的综合误差是否在一个参考典型间距内。</summary>
        private bool bestAcceptable;
        /// <summary>最新输入图片到参考锚点的距离，单位米；坐标无效时为正无穷，不能用于确认。</summary>
        private double latestError = double.PositiveInfinity;
        /// <summary>起点附近的局部前进方向，长度为一；由锚点前一参考点指向锚点，首点锚点使用后一参考点。</summary>
        private readonly ImageStartPoint startDirection;
        /// <summary>起点前一个参考区间长度，单位米，用于区分未到达 A 与已进入 A/B 区间。</summary>
        private readonly double approachLength;
        /// <summary>邻域自动选择允许的横向距离，单位米，沿用起点前一参考位置 A 到起点 B 的距离。</summary>
        private readonly double automaticRadius;
        /// <summary>起点邻域最接近锚点的有效图片 ID；同位置采样取首次进入区间的图片，初始为 -1。</summary>
        private int automaticImageId = -1;
        /// <summary>邻域候选与参考起点的最小空间距离，单位米，无候选时为正无穷。</summary>
        private double automaticDistance = double.PositiveInfinity;
        /// <summary>当前最接近起点的实际位置，单位米，用于观察候选之后的有效前进。</summary>
        private ImageStartPoint automaticPosition;
        /// <summary>最近一次用于后续前进计数的位置，不随重复采样累计权重。</summary>
        private ImageStartPoint automaticLastAdvancePosition;
        /// <summary>当前候选之后已观察到的有效前进位置数，更新更近候选或位姿无效时清零。</summary>
        private int automaticAdvances;
        /// <summary>当前进入区间的位置组 ID，-1 表示当前采样不在有效区间。</summary>
        private int automaticEligibleRun = -1;
        /// <summary>当前位置组中首次进入有效区间的实际图片 ID，防止把 A 点本身当成区间候选。</summary>
        private int automaticEligibleFirst = -1;
        /// <summary>是否已有可用于判断方向的横向邻域坐标及其纵向进度，进度原点为 B，单位米。</summary>
        private bool hasAutomaticProgress;
        /// <summary>上一有效横向邻域坐标沿局部方向的进度，单位米。</summary>
        private double previousAutomaticProgress;
        /// <summary>是否在横向邻域内观察到超过数值抖动的有效前进。</summary>
        private bool automaticForwardSeen;
        /// <summary>是否观察到明确反向；只反向而没有前进时，段末不自动建立偏移。</summary>
        private bool automaticReverseSeen;
        /// <summary>第一张有效坐标是否已在 B 之后且横向处于邻域内，用于兼容取像开始时已经越过起点的情况。</summary>
        private bool automaticStartedAfter;
        /// <summary>是否已经收到第一张有限坐标，避免后续图片重新定义采集开始位置。</summary>
        private bool automaticHasFirstPosition;

        /// <summary>已确认的实际起点图片 ID；确认前为 null，确认后保持不变。</summary>
        public int? MatchedImageId { get; private set; }
        /// <summary>轨迹选择时为综合误差，邻域自动选择时为所选位置组到参考起点的距离，单位米。</summary>
        public double BestError => UsedAutomaticSelection ? automaticDistance : bestError;
        /// <summary>是否使用起点邻域自动选帧；true 表示沿用空间区间规则，不能将其误标为严格轨迹唯一匹配。</summary>
        public bool UsedAutomaticSelection { get; private set; }
        /// <summary>确认方式的中文说明，供设置页和运行日志显示；确认前为空，确认后保持不变。</summary>
        public string ConfirmationMethod { get; private set; } = "";

        /// <summary>复制三点或五点参考轨迹，预计算累计距离及间距尺度，并创建固定容量的坐标与位置组窗口。</summary>
        /// <param name="startReference">有效多点基准，不允许为空；点数为三或五，所有相邻点必须可区分。</param>
        /// <exception cref="ArgumentException">基准为空、仍为旧双点模式或多点轨迹不合法。</exception>
        /// <remarks>复制后调用方修改原基准不会影响该匹配器；实例不需要释放原生资源。</remarks>
        public ImageStartSequenceMatcher(ImageStartReference startReference)
        {
            if (startReference == null || !startReference.UsesSequenceMatching || !startReference.IsValid)
                throw new ArgumentException("连续起点匹配需要有效的三点或五点基准。", nameof(startReference));
            reference = (ImageStartPoint[])startReference.Samples.Clone();
            anchorIndex = startReference.AnchorIndex;
            window = new ImageStartPoint[reference.Length];
            windowPositionRuns = new int[reference.Length];
            referenceSteps = new double[reference.Length - 1];
            referencePositions = new double[reference.Length];
            for (int index = 0; index < referenceSteps.Length; index++)
            {
                referenceSteps[index] = Distance(reference[index], reference[index + 1]);
                referencePositions[index + 1] = referencePositions[index] + referenceSteps[index];
            }
            double[] sortedSteps = (double[])referenceSteps.Clone();
            Array.Sort(sortedSteps);
            spacing = (sortedSteps[(sortedSteps.Length - 1) / 2] + sortedSteps[sortedSteps.Length / 2]) / 2;
            ImageStartPoint from = reference[anchorIndex > 0 ? anchorIndex - 1 : anchorIndex];
            ImageStartPoint to = reference[anchorIndex > 0 ? anchorIndex : anchorIndex + 1];
            approachLength = Distance(from, to);
            startDirection = new ImageStartPoint((to.X - from.X) / approachLength, (to.Y - from.Y) / approachLength, (to.Z - from.Z) / approachLength);
            automaticRadius = approachLength;
        }

        /// <summary>
        /// 输入下一张实际图片，更新轨迹及邻域候选；轨迹候选接近时确定性选帧，不再仅因分数差不足而长期拒绝。
        /// 无效坐标保留其图片位置，不能跳过后拼接成假的连续轨迹；图片 ID 有缺口时重置未确认候选。
        /// </summary>
        /// <param name="imageId">从零开始、严格递增的实际图片 ID；允许有缺口，但会清空尚未确认的连续窗口。</param>
        /// <param name="position">该实际图片的中心坐标，单位米；缺少有效位姿时传入包含 NaN 的采样值。</param>
        /// <returns>确认起点位置组时为 true，否则为 false；MatchedImageId 为该连续位置组最早的有效图片 ID。</returns>
        /// <exception cref="ArgumentOutOfRangeException">未确认时输入负数或不递增的图片 ID。</exception>
        /// <remarks>单线程顺序调用；确认后不再改变对应关系，也不再要求后续输入的 ID 顺序。</remarks>
        public bool AddPoint(int imageId, ImageStartPoint position)
        {
            if (MatchedImageId.HasValue) return true;
            if (imageId < 0 || imageId <= lastImageId) throw new ArgumentOutOfRangeException(nameof(imageId), "实际图片 ID 必须严格递增。");
            if (lastImageId >= 0 && (long)imageId != (long)lastImageId + 1)
            {
                nextSlot = windowCount = 0;
                bestWindowEnd = -1;
                bestImageId = secondImageId = -1;
                bestError = secondError = double.PositiveInfinity;
                bestAcceptable = false;
                positionRunStart = -1;
                automaticImageId = automaticEligibleRun = automaticEligibleFirst = -1;
                automaticDistance = double.PositiveInfinity;
                automaticAdvances = 0;
                hasAutomaticProgress = automaticForwardSeen = automaticReverseSeen = automaticStartedAfter = automaticHasFirstPosition = false;
            }
            // 相同机器人位姿可能覆盖多张采集图片，不能让它们互相竞争；仅容许百分之一帧间距的数值抖动。
            // 始终比较组首，且无效位姿会断开位置组，防止沿缓慢运动方向不断扩展或跨缺失坐标合并。
            if (!position.IsFinite) positionRunStart = -1;
            else if (positionRunStart < 0 || Distance(position, positionRunOrigin) > spacing * .01)
            {
                positionRunStart = imageId;
                positionRunOrigin = position;
            }
            lastImageId = imageId;
            window[nextSlot] = position;
            windowPositionRuns[nextSlot] = positionRunStart;
            nextSlot = (nextSlot + 1) % window.Length;
            windowCount = Math.Min(windowCount + 1, window.Length);
            latestError = position.IsFinite ? Distance(position, reference[anchorIndex]) : double.PositiveInfinity;
            UpdateAutomaticCandidate(imageId, position);
            if (windowCount < window.Length) return false;

            EvaluateWindow();
            return TryConfirm(false) || TryAutomaticConfirm(false);
        }

        /// <summary>段末优先采用轨迹结果，否则按已进入起点区间的最近有效坐标完成自动选帧。</summary>
        /// <returns>已有可用起点时为 true；无有效坐标、未进入起点区间、横向远离或仅有明确反向运动时为 false。</returns>
        /// <remarks>允许最后一个有效图片、短采样或采集开始已经越过 B 的数据成为起点；不会用固定 ID 伪造缺失坐标。</remarks>
        public bool Complete()
        {
            return MatchedImageId.HasValue || TryConfirm(true) || TryAutomaticConfirm(true);
        }

        /// <summary>跟踪进入 A/B 或越过 B 的有效位置，并记录与起点最近的图片及后续前进信息。</summary>
        /// <param name="imageId">当前严格递增的实际图片 ID，不允许压缩或替换原始编号。</param>
        /// <param name="position">当前中心位置，单位米；NaN 会中断方向及前进计数，但不伪造坐标。</param>
        /// <remarks>仅更新本实例托管状态，不分配逐帧集合；横向邻域以参考间距为尺度，A 点本身不属于起点区间。</remarks>
        private void UpdateAutomaticCandidate(int imageId, ImageStartPoint position)
        {
            if (!position.IsFinite || double.IsNaN(latestError) || double.IsInfinity(latestError))
            {
                hasAutomaticProgress = false;
                automaticAdvances = 0;
                automaticEligibleRun = automaticEligibleFirst = -1;
                return;
            }
            ImageStartPoint anchor = reference[anchorIndex];
            double dx = position.X - anchor.X, dy = position.Y - anchor.Y, dz = position.Z - anchor.Z;
            double progress = dx * startDirection.X + dy * startDirection.Y + dz * startDirection.Z;
            double lx = dx - progress * startDirection.X, ly = dy - progress * startDirection.Y, lz = dz - progress * startDirection.Z;
            double lateral = Math.Sqrt(lx * lx + ly * ly + lz * lz);
            bool inLateralRange = lateral <= automaticRadius * (1 + 1e-12);
            if (!automaticHasFirstPosition)
            {
                automaticHasFirstPosition = true;
                automaticStartedAfter = inLateralRange && progress >= -spacing * 1e-9;
            }
            if (inLateralRange)
            {
                if (hasAutomaticProgress)
                {
                    if (progress > previousAutomaticProgress + spacing * .05) automaticForwardSeen = true;
                    if (progress < previousAutomaticProgress - spacing * .05) automaticReverseSeen = true;
                }
                previousAutomaticProgress = progress;
                hasAutomaticProgress = true;
            }
            else hasAutomaticProgress = false;
            if (!inLateralRange || progress <= -approachLength + spacing * 1e-9)
            {
                automaticEligibleRun = automaticEligibleFirst = -1;
                return;
            }
            if (automaticEligibleRun != positionRunStart)
            {
                automaticEligibleRun = positionRunStart;
                automaticEligibleFirst = imageId;
            }
            if (automaticImageId < 0 || latestError < automaticDistance - spacing * 1e-9)
            {
                automaticImageId = automaticEligibleFirst;
                automaticDistance = latestError;
                automaticPosition = automaticLastAdvancePosition = position;
                automaticAdvances = 0;
                return;
            }
            double forward = (position.X - automaticPosition.X) * startDirection.X
                + (position.Y - automaticPosition.Y) * startDirection.Y + (position.Z - automaticPosition.Z) * startDirection.Z;
            if (latestError > automaticDistance + spacing * .05 && forward >= spacing * .25
                && Distance(position, automaticLastAdvancePosition) >= spacing * .25)
            {
                automaticAdvances++;
                automaticLastAdvancePosition = position;
            }
        }

        /// <summary>按有效起点邻域自动确定图片，使轨迹评分或近似候选不再成为唯一阻塞条件。</summary>
        /// <param name="atEnd">false 时需观察候选后的两个有效前进位置或持续停在起点；true 时完成有效区间的最终选帧。</param>
        /// <returns>已自动确定起点返回 true；缺少有效区间候选或明确反向、尚未通过起点时返回 false。</returns>
        /// <remarks>仅返回实际观测图片 ID，不改参数、不读取图片像素；自动方式单独标记，不能声称物理帧零误差。</remarks>
        private bool TryAutomaticConfirm(bool atEnd)
        {
            if (automaticImageId < 0 || (!automaticForwardSeen && automaticReverseSeen)) return false;
            if (!atEnd)
            {
                if (double.IsNaN(latestError) || double.IsInfinity(latestError)) return false;
                bool stayedAtStart = automaticDistance <= spacing * .25 && positionRunStart == automaticImageId
                    && (long)lastImageId - automaticImageId + 1 >= reference.Length;
                // 已有合格轨迹时沿用短观察期；连续停在起点时可直接按已知位置确定组首，无须等机器人再次移动。
                if (bestAcceptable && !stayedAtStart) return false;
                ImageStartPoint anchor = reference[anchorIndex];
                double latestProgress = (automaticLastAdvancePosition.X - anchor.X) * startDirection.X
                    + (automaticLastAdvancePosition.Y - anchor.Y) * startDirection.Y
                    + (automaticLastAdvancePosition.Z - anchor.Z) * startDirection.Z;
                // 横向仍受邻域限制；纵向允许一次跳过 B，不能因相机未恰好拍到 B 附近而永久等待。
                bool passedStart = automaticAdvances >= 2 && latestProgress >= -spacing * 1e-9;
                if (!stayedAtStart && !passedStart) return false;
                ConfirmationMethod = stayedAtStart ? "起点同位置首帧自动选定"
                    : automaticStartedAfter ? "采集已越起点，按有效位置自动选定" : "起点邻域最近位置自动选定";
            }
            else ConfirmationMethod = "段末按有效起点区间自动选定";
            UsedAutomaticSelection = true;
            MatchedImageId = automaticImageId;
            return true;
        }

        /// <summary>
        /// 将完整窗口投影到参考折线，验证横向贴合、整体前进及起点覆盖后，将各图片所属的位置组加入候选比较。
        /// 局部步长不再逐段配对，避免一张延迟、后续数张密集的正常采样被拒绝；仍限制整体跨度及回退幅度。
        /// </summary>
        /// <remarks>只修改本实例的候选状态；不做自由平移或旋转，不分配逐帧集合，必须顺序调用。</remarks>
        private void EvaluateWindow()
        {
            double sum = 0, largest = 0, firstPosition = 0, previousPosition = 0, pathLength = 0;
            for (int index = 0; index < reference.Length; index++)
            {
                ImageStartPoint point = window[(nextSlot + index) % window.Length];
                if (!point.IsFinite) return;
                ProjectToReference(point, out double progress, out double distance);
                if (double.IsInfinity(distance) || double.IsNaN(distance)) return;
                sum += distance * distance;
                largest = Math.Max(largest, distance);
                if (index == 0) firstPosition = progress;
                else
                {
                    // 容许小幅插值抖动和重复位置；明显反向运动不能凭相似位置通过。
                    if (progress < previousPosition - spacing * .1) return;
                    pathLength += Distance(window[(nextSlot + index - 1) % window.Length], point);
                }
                previousPosition = progress;
            }
            double pathError = Math.Sqrt(sum / reference.Length);
            double span = previousPosition - firstPosition;
            double referenceSpan = referencePositions[referencePositions.Length - 1];
            // 对整体跨度而非每张的步长作限制，同时要求窗口覆盖固定坐标中的参考起点。
            if (pathError > spacing * .5 || largest > spacing * (1 + 1e-12)
                || span < referenceSpan * .5 || span > referenceSpan * 2
                || pathLength > span * 2
                || firstPosition > referencePositions[anchorIndex] + spacing * .1
                || previousPosition < referencePositions[anchorIndex] - spacing * .1) return;
            for (int index = 0; index < reference.Length; index++)
            {
                ImageStartPoint point = window[(nextSlot + index) % window.Length];
                double anchorDistance = Distance(point, reference[anchorIndex]);
                double error = Math.Sqrt(anchorDistance * anchorDistance + pathError * pathError);
                ConsiderCandidate(windowPositionRuns[(nextSlot + index) % window.Length], error);
            }
        }

        /// <summary>求实际点在参考折线上最近位置的累计距离和空间偏差，保留绝对坐标约束。</summary>
        /// <param name="point">需要比较的有限三维中心坐标，单位米。</param>
        /// <param name="progress">输出从参考首点起的沿线距离，单位米；首尾允许最多一个参考窗口长度的切线延伸。</param>
        /// <param name="distance">输出到最近投影位置的距离，单位米；不会通过额外平移消除横向偏差。</param>
        /// <remarks>有限延伸用于验证锚点位于首尾时的邻域，不会让整段任意越过起点的轨迹成为候选。</remarks>
        private void ProjectToReference(ImageStartPoint point, out double progress, out double distance)
        {
            progress = 0;
            distance = double.PositiveInfinity;
            double extension = referencePositions[referencePositions.Length - 1];
            for (int index = 0; index < referenceSteps.Length; index++)
            {
                ImageStartPoint from = reference[index], to = reference[index + 1];
                double dx = to.X - from.X, dy = to.Y - from.Y, dz = to.Z - from.Z;
                double fraction = ((point.X - from.X) * dx + (point.Y - from.Y) * dy + (point.Z - from.Z) * dz)
                    / (referenceSteps[index] * referenceSteps[index]);
                double minimum = index == 0 ? -extension / referenceSteps[index] : 0;
                double maximum = index == referenceSteps.Length - 1 ? 1 + extension / referenceSteps[index] : 1;
                fraction = Math.Max(minimum, Math.Min(maximum, fraction));
                double error = Distance(point, new ImageStartPoint(from.X + fraction * dx, from.Y + fraction * dy, from.Z + fraction * dz));
                if (error < distance)
                {
                    distance = error;
                    progress = referencePositions[index] + fraction * referenceSteps[index];
                }
            }
        }

        /// <summary>按连续位置组首张图片 ID 合并重复候选，仅保留误差最小的两个不同位置组。</summary>
        /// <param name="imageId">经当前完整窗口验证的位置组首张实际图片 ID；该组可长于窗口，仍以组首作为固定起点。</param>
        /// <param name="error">该组当前图片到锚点的距离与窗口横向误差的综合值，单位米，用于改善位置组分数。</param>
        /// <remarks>同位置图片只改善一组分数；近似相同误差保留先到的候选，防止浮点噪声造成来回换帧。</remarks>
        private void ConsiderCandidate(int imageId, double error)
        {
            if (double.IsNaN(error) || double.IsInfinity(error)) return;
            if (imageId == bestImageId && error >= bestError - spacing * 1e-9) return;
            if (error < bestError - spacing * 1e-9)
            {
                if (imageId != bestImageId)
                {
                    secondError = bestError;
                    secondImageId = bestImageId;
                }
                bestError = error;
                bestImageId = imageId;
                bestWindowEnd = lastImageId;
                bestAcceptable = error <= spacing * (1 + 1e-12);
            }
            else if (imageId != bestImageId && error < secondError)
            {
                secondError = error;
                secondImageId = imageId;
            }
        }

        /// <summary>根据轨迹误差及后续位置确认起点，近似候选按先到顺序选定，不再把误差差距小作为拒绝条件。</summary>
        /// <param name="atEnd">true 表示采集已结束，可直接比较已观测候选；false 表示还需最优窗口后的两个采样及离开起点的有效位置。</param>
        /// <returns>满足条件并锁定锚点时为 true，否则为 false。</returns>
        private bool TryConfirm(bool atEnd)
        {
            if (!bestAcceptable || bestWindowEnd < 0) return false;
            if (!atEnd && ((long)lastImageId < (long)bestWindowEnd + 2
                || double.IsNaN(latestError) || double.IsInfinity(latestError)
                || latestError <= bestError + spacing * 1e-9)) return false;
            MatchedImageId = bestImageId;
            ConfirmationMethod = secondError - bestError < spacing * .1
                ? "连续轨迹，接近候选按固定顺序选定" : "连续轨迹选定";
            return true;
        }

        /// <summary>返回当前未确认的具体原因，区分采样不足、轨迹偏离及不同位置组分数接近。</summary>
        /// <returns>包含图片 ID、毫米误差或等待条件的中文说明；不改变候选或确认状态。</returns>
        /// <remarks>仅从拥有匹配器的线程读取；不调用 Complete，也不会建立临时图参映射。</remarks>
        public string GetDiagnosticMessage()
        {
            if (MatchedImageId.HasValue) return "已选定起点图片 " + MatchedImageId.Value + "，" + ConfirmationMethod;
            if (windowCount < window.Length) return $"连续采样不足：{windowCount}/{window.Length} 张";
            if (automaticImageId >= 0)
                return $"起点邻域候选 {automaticImageId}，距离 {automaticDistance * 1000:F3} mm，等待后续有效前进位置";
            if (bestImageId < 0) return $"未匹配：无同向且覆盖起点的连续轨迹（横向容差 {spacing * 500:F3} mm）";
            if (!bestAcceptable) return $"未匹配：最近图片 {bestImageId} 的定位误差 {bestError * 1000:F3} mm，超过 {spacing * 1000:F3} mm";
            return $"候选图片 {bestImageId}，定位误差 {bestError * 1000:F3} mm，等待后续有效位置确认";
        }

        /// <summary>计算两个米制中心位置之间的欧氏距离。</summary>
        /// <param name="from">起始位置，单位米。</param>
        /// <param name="to">目标位置，单位米。</param>
        /// <returns>两点距离，单位米；非有限输入会产生非有限结果，由调用处拒绝。</returns>
        private static double Distance(ImageStartPoint from, ImageStartPoint to)
        {
            double dx = to.X - from.X, dy = to.Y - from.Y, dz = to.Z - from.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }

    /// <summary>
    /// 在固定参数 ID 和单次采集图片 ID 之间执行偏移换算，不移动参数、不改写原始图片索引。
    /// 偏移定义为实际起点图片 ID 减去参考起点参数 ID；零偏移也用于未设置起点的旧配置。
    /// </summary>
    /// <remarks>所有方法均无共享可变状态；空偏移表示已定义基准但本批尚未成功匹配。</remarks>
    public static class ImageParameterAlignment
    {
        /// <summary>将固定参数 ID 转为本批实际图片 ID，并检查图片范围。</summary>
        /// <param name="parameterId">从零开始的参数 ID；负值视为无效选择。</param>
        /// <param name="offset">本批临时偏移；null 表示没有可用对应关系。</param>
        /// <param name="imageCount">本批实际图片数量，允许为零。</param>
        /// <returns>有效实际图片 ID；未对齐、越界或无图片时返回 -1，不夹到首尾图片。</returns>
        public static int GetImageId(int parameterId, int? offset, int imageCount)
        {
            if (parameterId < 0 || !offset.HasValue) return -1;
            long id = (long)parameterId + offset.Value;
            return id >= 0 && id < imageCount ? (int)id : -1;
        }

        /// <summary>将本批实际图片 ID 转为参数 ID，并检查参数范围。</summary>
        /// <param name="imageId">从零开始的实际图片 ID；负值视为无效图片。</param>
        /// <param name="offset">本批临时偏移；null 表示没有可用对应关系。</param>
        /// <param name="parameterCount">当前相机可用参数数量，允许为零。</param>
        /// <returns>有效参数 ID；未对齐或超出参数范围时返回 -1。</returns>
        public static int GetParameterId(int imageId, int? offset, int parameterCount)
        {
            if (imageId < 0 || !offset.HasValue) return -1;
            long id = (long)imageId - offset.Value;
            return id >= 0 && id < parameterCount ? (int)id : -1;
        }
    }
}

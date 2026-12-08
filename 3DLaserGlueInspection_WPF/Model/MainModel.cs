using _3DLaserGlueInspection;
using LiveCharts.Wpf;
using LiveCharts;
using RAIVASCS.Common;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Globalization;
using System.Windows.Data;




namespace _3DLaserGlueInspection
{
    public class ImageResultRecord : NotifyBase
    {
        //public string Cam1 { get; set; }
        //public string Cam2 { get; set; }
        //public string Cam3 { get; set; }
        //public string Cam4 { get; set; }
        //public string Cam1Result { get; set; }
        //public string Cam2Result { get; set; }
        //public string Cam3Result { get; set; }
        //public string Cam4Result { get; set; }

        private string _cam1;
        public string Cam1
        {
            get => _cam1;
            set { _cam1 = value; DoNotify(); }
        }

        private string _cam1Result;
        public string Cam1Result
        {
            get => _cam1Result;
            set { _cam1Result = value; DoNotify(); }
        }

        private string _cam2;
        public string Cam2
        {
            get => _cam2;
            set { _cam2 = value; DoNotify(); }
        }

        private string _cam2Result;
        public string Cam2Result
        {
            get => _cam2Result;
            set { _cam2Result = value; DoNotify(); }
        }

        private string _cam3;
        public string Cam3
        {
            get => _cam3;
            set { _cam3 = value; DoNotify(); }
        }

        private string _cam3Result;
        public string Cam3Result
        {
            get => _cam3Result;
            set { _cam3Result = value; DoNotify(); }
        }

        private string _cam4;
        public string Cam4
        {
            get => _cam4;
            set { _cam4 = value; DoNotify(); }
        }

        private string _cam4Result;
        public string Cam4Result
        {
            get => _cam4Result;
            set { _cam4Result = value; DoNotify(); }
        }
    }
 

    /// <summary>
    /// 当前一轮检测中一张 NG 图片的定位记录，用于界面回看和后台归档。
    /// 相机、分段与采集时间键共同定位检测数据，段内序号与现有图片列表一致。
    /// </summary>
    /// <remarks>构造后只读，可跨线程传递。记录不持有图像或非托管资源。</remarks>
    public sealed class NgImageResultRecord
    {
        /// <summary>本帧所属的相机键，例如 Cam1。</summary>
        public string CameraKey { get; }

        /// <summary>从零开始的检测段索引。</summary>
        public int SegmentIndex { get; }

        /// <summary>从零开始的段内采集帧索引。</summary>
        public int ImageIndex { get; }

        /// <summary>本帧在该相机及分段图像集合中的采集时间键。</summary>
        internal long ImageKey { get; }

        /// <summary>记录已经判定为 NG 的一帧，供列表和存图使用相同的帧标识。</summary>
        /// <param name="cameraKey">检测配置中的非空相机键，例如 Cam1。</param>
        /// <param name="segmentIndex">本帧所在的检测段索引，从零开始。</param>
        /// <param name="imageIndex">本帧在该段的采集顺序索引，从零开始。</param>
        /// <param name="imageKey">该相机和分段用于索引本帧结果的采集时间键。</param>
        internal NgImageResultRecord(string cameraKey, int segmentIndex, int imageIndex, long imageKey)
        {
            CameraKey = cameraKey;
            SegmentIndex = segmentIndex;
            ImageIndex = imageIndex;
            ImageKey = imageKey;
        }
    }

    /// <summary>
    /// 表示 NG 图片列表中的一个采集位置。相同检测段和段内帧号的各相机共用一行，
    /// 各列只保存本相机实际判为 NG 的帧，未收到 NG 结果的列保持空白。
    /// </summary>
    /// <remarks>由界面线程创建和更新。行只保存帧标识，不持有图像资源。</remarks>
    public sealed class NgImageResultRow : NotifyBase
    {
        /// <summary>按 Cam1 到 Cam4 顺序存放本行各相机的 NG 帧，空引用表示该相机在此位置没有 NG 结果。</summary>
        private readonly NgImageResultRecord[] frames = new NgImageResultRecord[4];

        /// <summary>所有非空列共用的段号与帧号文本，与普通图片列表格式相同。</summary>
        private readonly string frameNumber;

        /// <summary>本行所属检测段的零基索引。</summary>
        internal int SegmentIndex { get; }

        /// <summary>本行在检测段内的零基采集帧索引。</summary>
        internal int ImageIndex { get; }

        /// <summary>相机 1 的 NG 编号；无 NG 时为空。</summary>
        public string Cam1 => frames[0] != null ? frameNumber : null;

        /// <summary>相机 2 的 NG 编号；无 NG 时为空。</summary>
        public string Cam2 => frames[1] != null ? frameNumber : null;

        /// <summary>相机 3 的 NG 编号；无 NG 时为空。</summary>
        public string Cam3 => frames[2] != null ? frameNumber : null;

        /// <summary>相机 4 的 NG 编号；无 NG 时为空。</summary>
        public string Cam4 => frames[3] != null ? frameNumber : null;

        /// <summary>创建一个采集位置的空行并生成统一的编号文本，后续由各相机的 NG 结果填充。</summary>
        /// <param name="segmentIndex">本行对应的检测段索引，从零开始。</param>
        /// <param name="imageIndex">该检测段内的采集帧索引，从零开始。</param>
        internal NgImageResultRow(int segmentIndex, int imageIndex)
        {
            SegmentIndex = segmentIndex;
            ImageIndex = imageIndex;
            frameNumber = $"{segmentIndex}:{imageIndex}";
        }

        /// <summary>保存一台相机在此位置的 NG 帧标识，通知界面更新对应列。</summary>
        /// <param name="frame">与本行检测段和帧号一致的结果，所属相机须为 Cam1 至 Cam4。</param>
        /// <remarks>仅由界面线程调用；同一相机重复报告时更新该列的帧标识。</remarks>
        internal void SetFrame(NgImageResultRecord frame)
        {
            frames[frame.CameraKey[3] - '1'] = frame;
            DoNotify(frame.CameraKey);
        }

        /// <summary>取得选中相机列的帧标识，用于定位该相机的实际检测结果。</summary>
        /// <param name="cameraIndex">相机的零基索引，0 至 3 分别对应 Cam1 至 Cam4。</param>
        /// <returns>有 NG 结果时返回该相机帧；列为空或索引超出范围时返回空引用。</returns>
        internal NgImageResultRecord GetFrame(int cameraIndex)
        {
            return cameraIndex >= 0 && cameraIndex < frames.Length ? frames[cameraIndex] : null;
        }
    }

    public class CarResultRecord : NotifyBase
    {
        public string CarDetTime { get; set; }
        public string CarID { get; set; }

        public string GlueV { get; set; }

        public string GlueLenth { get; set; }
        public string CarResult { get; set; }

    }




    public class LogRecord : NotifyBase
    {
        public string LogTime { get; set; }
        public string LogInfo { get; set; }
        public string LogResult { get; set; }

    }


    public class MainModel : NotifyBase
    {

        int OKCount = 0;
        int NGCount = 0;
        int totalCount = 0;
        string passRate = "0.0%";
        string robotCommunicationLabelColor = "Gray";
        string camCommunicationLabelColor = "Gray";
        string softwareRunLabelColor = "Gray";
        string jobSwitchLabelColor = "Gray";

        string buttonRunContent = _3DLaserGlueInspection.Resources.LanguageDict.Start;
        string buttonRunTag = "\ue658";

        ObservableCollection<ImageResultRecord> _imageResultRecords = new ObservableCollection<ImageResultRecord>();
        ObservableCollection<CarResultRecord> _carResultRecords = new ObservableCollection<CarResultRecord>();


        ObservableCollection<LogRecord> _logRecord = new ObservableCollection<LogRecord>();

        string productID = "--";
        string name = "--";
        string VIN = "-----------------";
        string time = "-----------------";
        string result = "--";
        string resultColor = "White";


        public int OKCountControl { get { return OKCount; } set { OKCount = value; UpdatePie(); this.DoNotify(); } }
        public int NGCountControl { get { return NGCount; } set { NGCount = value; UpdatePie(); this.DoNotify(); } }
        public int totalCountControl { get { return totalCount; } set { totalCount = value; this.DoNotify(); } }
        public string passRateControl { get { return passRate; } set { passRate = value; this.DoNotify(); } }

        public MainModel()
        {
            InitPie();
        }

        private SeriesCollection _pieResultSeries;
        public SeriesCollection PieResultSeries
        {
            get => _pieResultSeries;
            set { _pieResultSeries = value; this.DoNotify(); }
        }
        /// <summary>
        /// 初始化饼图（放在构造函数中调用）
        /// </summary>
        private void InitPie()
        {
            PieResultSeries = new SeriesCollection
            {
                new PieSeries
                {
                    Title        = "OK",
                    DataLabels   = true,
                    Fill         = Brushes.LightGreen,
                    FontSize     = 14,
                    Stroke       = Brushes.White,
                    Values       = new ChartValues<double> { 0 }
                },
                new PieSeries
                {
                    Title        = "NG",
                    DataLabels   = true,
                    Fill         = Brushes.Red,
                    FontSize     = 14,
                    Stroke       = Brushes.White,
                    Values       = new ChartValues<double> { 0 }
                }
            };
        }

        /// <summary>
        /// 饼图跟随计数变化
        /// </summary>
        private void UpdatePie()
        {
            if (PieResultSeries == null) return;
            PieResultSeries[0].Values[0] = (double)OKCount;
            PieResultSeries[1].Values[0] = (double)NGCount;
        }


        public string robotCommunicationLabelColorControl { get { return robotCommunicationLabelColor; } set { robotCommunicationLabelColor = value; this.DoNotify(); } }
        public string camCommunicationLabelColorControl { get { return camCommunicationLabelColor; } set { camCommunicationLabelColor = value; this.DoNotify(); } }
        public string softwareRunLabelColorControl { get { return softwareRunLabelColor; } set { softwareRunLabelColor = value; this.DoNotify(); } }

        /// <summary>运行按钮右侧作业指示灯的背景颜色，灰色表示空闲，浅绿色表示已收到切换作业信号。</summary>
        /// <remarks>由检测主线程按信号更新，设值后通过属性通知刷新主窗口的 WPF 绑定。</remarks>
        public string jobSwitchLabelColorControl
        {
            get { return jobSwitchLabelColor; }
            set
            {
                jobSwitchLabelColor = value;
                this.DoNotify();
            }
        }

        public string buttonRunContentControl { get { return buttonRunContent; } set { buttonRunContent = value; this.DoNotify(); } }
        public string buttonRunTagControl { get { return buttonRunTag; } set { buttonRunTag = value; this.DoNotify(); } }

        public ObservableCollection<ImageResultRecord> ImageResultRecords { get { return _imageResultRecords; } set { _imageResultRecords = value; this.DoNotify(); } }

        /// <summary>本轮 NG 结果行，按检测段和段内帧号升序排列，由界面线程更新和清空。</summary>
        public ObservableCollection<NgImageResultRow> NgImageResultRecords { get; } = new ObservableCollection<NgImageResultRow>();

        /// <summary>
        /// 按检测段和帧号二分定位 NG 行。多个相机对同一位置的结果合并到同一行，
        /// 相机结果到达顺序不同时仍按采集编号排列。
        /// </summary>
        /// <param name="frame">已判为 NG 的单帧记录，相机为 Cam1 至 Cam4，段号和帧号均从零开始。</param>
        /// <remarks>仅由界面线程调用。加入新位置时插入一行，已有位置只通知对应相机列。</remarks>
        internal void AddNgImageResult(NgImageResultRecord frame)
        {
            int lower = 0;
            int upper = NgImageResultRecords.Count;
            while (lower < upper)
            {
                int middle = lower + (upper - lower) / 2;
                var candidate = NgImageResultRecords[middle];
                if (candidate.SegmentIndex < frame.SegmentIndex
                    || (candidate.SegmentIndex == frame.SegmentIndex && candidate.ImageIndex < frame.ImageIndex))
                    lower = middle + 1;
                else
                    upper = middle;
            }

            if (lower < NgImageResultRecords.Count)
            {
                var existing = NgImageResultRecords[lower];
                if (existing.SegmentIndex == frame.SegmentIndex && existing.ImageIndex == frame.ImageIndex)
                {
                    existing.SetFrame(frame);
                    return;
                }
            }

            var row = new NgImageResultRow(frame.SegmentIndex, frame.ImageIndex);
            row.SetFrame(frame);
            NgImageResultRecords.Insert(lower, row);
        }

        public string productIDControl { get { return productID; } set { productID = value; this.DoNotify(); } }
        public string nameControl { get { return name; } set { name = value; this.DoNotify(); } }
        public string VINControl { get { return VIN; } set { VIN = value; this.DoNotify(); } }
        public string timeControl { get { return time; } set { time = value; this.DoNotify(); } }
        public string resultControl { get { return result; } set { result = value; this.DoNotify(); } }
        public string resultColorControl { get { return resultColor; } set { resultColor = value; this.DoNotify(); } }

        public ObservableCollection<CarResultRecord> CarResultRecords { get { return _carResultRecords; } set { _carResultRecords = value; this.DoNotify(); } }


        public ObservableCollection<LogRecord> LogRecords { get { return _logRecord; } set { _logRecord = value; this.DoNotify(); } }


     

    }
}

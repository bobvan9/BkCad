// Simplified Chinese display texts for the Paint workspace: dialogs, toolbar,
// canvas start screen, title bar, startup chooser and file filters.

namespace BkCad.Editor;

public static partial class TranslationsZh
{
    private static void AddPaint(Dictionary<string, string> m)
    {
        // Title bar and startup chooser.
        m["Paint Editor"] = "图片编辑";
        m["Switch to Paint"] = "切换到画图";
        m["Switch to PIC"] = "切换到 PIC";
        m["Paint"] = "画图";
        m["Create PDF, a drawing or a picture, or open an existing file."] = "新建 PDF、图形或图片，或打开已有文件。";
        m["Create PDF or a drawing, or open an existing file."] = "新建 PDF 或图形，或打开已有文件。";
        m["Create a drawing or a picture, or open an existing file."] = "新建图形或图片，或打开已有文件。";
        m["Create a drawing, or open an existing file."] = "新建图形，或打开已有文件。";
        m["Supported: {0}."] = "支持：{0}。";
        m["3D models: STEP/STP, IGES/IGS, STL, SLDPRT, X_T, BK3D, JSON."] = "3D 模型：STEP/STP、IGES/IGS、STL、SLDPRT、X_T、BK3D、JSON。";
        m["Supported files ({0})|{0}"] = "支持的文件 ({0})|{0}";
        m["PDF documents (*.pdf)|*.pdf"] = "PDF 文档 (*.pdf)|*.pdf";
        m["Dimension files (*.bk2d)|*.bk2d"] = "尺寸文件 (*.bk2d)|*.bk2d";
        m["Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad"] = "图形 (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad";
        m["3D parts and models (*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl)|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl"] =
            "3D 零件与模型 (*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl)|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl";
        m["Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp"] =
            "图片 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp";
        m["Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|PNG (*.png)|*.png|JPEG (*.jpg;*.jpeg)|*.jpg;*.jpeg|BMP (*.bmp)|*.bmp|GIF (*.gif)|*.gif|WebP (*.webp)|*.webp|All files (*.*)|*.*"] =
            "图片 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|PNG (*.png)|*.png|JPEG (*.jpg;*.jpeg)|*.jpg;*.jpeg|BMP (*.bmp)|*.bmp|GIF (*.gif)|*.gif|WebP (*.webp)|*.webp|所有文件 (*.*)|*.*";
        m["Supported files (*.pdf;*.bk2d;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.pdf;*.bk2d;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|PDF documents (*.pdf)|*.pdf|Dimension files (*.bk2d)|*.bk2d|Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|3D parts and models (*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl)|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files (*.*)|*.*"] =
            "支持的文件 (*.pdf;*.bk2d;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.pdf;*.bk2d;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|PDF 文档 (*.pdf)|*.pdf|尺寸文件 (*.bk2d)|*.bk2d|图形 (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|3D 零件与模型 (*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl)|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|图片 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|所有文件 (*.*)|*.*";

        // Toolbar.
        m["Paint tools"] = "画图工具";
        m["New picture"] = "新建图片";
        m["Open picture..."] = "打开图片...";
        m["Paste from clipboard"] = "从剪贴板粘贴";
        m["Copy to clipboard"] = "复制到剪贴板";
        m["Save picture"] = "保存图片";
        m["Save picture as..."] = "图片另存为...";
        m["Rotate left 90°"] = "向左旋转 90°";
        m["Rotate right 90°"] = "向右旋转 90°";
        m["Rotate by angle..."] = "按角度旋转...";
        m["Flip horizontal"] = "水平翻转";
        m["Flip vertical"] = "垂直翻转";
        m["Resize picture..."] = "调整图片大小...";
        m["Merge pictures..."] = "合并图片...";
        m["Export picture..."] = "输出图片...";
        m["Batch compress..."] = "批量压缩...";
        m["Actual size"] = "实际大小";
        m["Fit to window"] = "适应窗口";
        m["Fill shapes"] = "填充图形";
        m["Draw rectangles and ellipses filled with the current color"] = "用当前颜色填充矩形和椭圆";
        m["Stroke width"] = "线条粗细";
        m["Current color"] = "当前颜色";
        m["Pick a custom color"] = "选择自定义颜色";
        m["Color: Black"] = "颜色: 黑色";
        m["Color: White"] = "颜色: 白色";
        m["Color: Gray"] = "颜色: 灰色";
        m["Color: Red"] = "颜色: 红色";
        m["Color: Orange"] = "颜色: 橙色";
        m["Color: Yellow"] = "颜色: 黄色";
        m["Color: Green"] = "颜色: 绿色";
        m["Color: Cyan"] = "颜色: 青色";
        m["Color: Blue"] = "颜色: 蓝色";
        m["Color: Purple"] = "颜色: 紫色";
        m["Color: Pink"] = "颜色: 粉色";
        m["Color: Brown"] = "颜色: 棕色";

        // Tools.
        m["Brush"] = "画笔";
        m["Eraser"] = "橡皮擦";
        m["Fill"] = "填充";
        m["Color picker"] = "取色器";
        m["Arrow"] = "箭头";
        m["Highlight"] = "高亮";
        m["Number"] = "编号";
        m["Mosaic"] = "马赛克";
        m["Blur"] = "模糊";
        m["Copy"] = "复制";
        m["Cut"] = "剪切";
        m["Crop"] = "裁剪";

        // Canvas start screen and status bar.
        m["Picture canvas"] = "图片画布";
        m["View mode"] = "查看模式";
        m["No picture open"] = "未打开图片";
        m["Create a new picture or open an image file to start painting."] = "新建图片或打开图像文件以开始绘制。";
        m["Create a new picture, open an image file, or paste from the clipboard to start painting."] =
            "新建图片、打开图像文件或从剪贴板粘贴以开始绘制。";
        m["Supported: PNG, JPG, BMP, GIF and WebP."] = "支持：PNG、JPG、BMP、GIF 和 WebP。";
        m["Zoom {0}"] = "缩放 {0}";

        // Workspace messages.
        m["Untitled.png"] = "未命名.png";
        m["Open picture"] = "打开图片";
        m["Close picture"] = "关闭图片";
        m["Save picture as"] = "图片另存为";
        m["Export picture"] = "输出图片";
        m["Batch compress"] = "批量压缩";
        m["Choose the folder for the compressed pictures"] = "选择压缩后图片的保存位置";
        m["Pasted picture"] = "粘贴的图片";
        m["Merged"] = "合并图片";
        m["The picture has unsaved changes. Discard them?"] = "图片有未保存的更改，确定要放弃吗？";
        m["The picture has unsaved changes. Save before closing?"] = "图片有未保存的更改。是否保存？";
        m["Could not open the picture. {0}"] = "无法打开图片。{0}";
        m["Could not save the picture. {0}"] = "无法保存图片。{0}";
        m["Could not merge the pictures. {0}"] = "无法合并图片。{0}";
        m["Compressed {0} pictures, size {1} → {2}."] = "已压缩 {0} 张图片，大小 {1} → {2}。";
        m["{0} files could not be processed."] = "{0} 个文件无法处理。";

        // Dialogs.
        m["Resize picture"] = "调整图片大小";
        m["Width (px)"] = "宽度 (px)";
        m["Height (px)"] = "高度 (px)";
        m["Black"] = "黑色";
        m["Keep aspect ratio"] = "保持宽高比";
        m["Pixels are resampled with a high-quality filter."] = "像素将使用高质量滤镜重新采样。";
        m["Enter a width and height from 1 to 20000 pixels."] = "请输入 1 到 20000 像素的宽度和高度。";
        m["The picture is too large."] = "图片过大。";
        m["Rotate by angle"] = "按角度旋转";
        m["Angle (degrees)"] = "角度 (度)";
        m["Positive angles turn clockwise. The canvas grows to fit the rotated picture; new corners stay transparent."] =
            "正角度为顺时针方向旋转。画布会扩展以容纳旋转后的图片，新增的角保持透明。";
        m["Enter an angle in degrees."] = "请输入角度。";
        m["Add text"] = "添加文字";
        m["Add"] = "添加";
        m["Font size (px)"] = "字号 (px)";
        m["Bold"] = "粗体";
        m["Enter some text."] = "请输入文字。";
        m["Enter a font size from 4 to 500 pixels."] = "字号请输入 4 到 500 像素。";
        m["Compress"] = "压缩";
        m["Quality"] = "质量";
        m["Max long edge (px)"] = "最长边 (px)";
        m["PNG is lossless and ignores the quality value; JPEG and WebP use quality 1–100."] =
            "PNG 为无损格式，会忽略质量值；JPEG 和 WebP 使用 1–100 的质量值。";
        m["0 or empty keeps the original size. Smaller pictures are never scaled up."] =
            "填 0 或留空保持原始尺寸；较小的图片不会被放大。";
        m["Enter a quality from 1 to 100."] = "质量请输入 1 到 100。";
        m["Enter a maximum long edge from 0 to 20000 pixels."] = "最长边请输入 0 到 20000 像素。";
        m["Applies to {0} selected pictures."] = "将应用于所选的 {0} 张图片。";
        m["Result: {0} × {1} px, {2}"] = "结果：{0} × {1} px，{2}";
        m["Merge pictures"] = "合并图片";
        m["Merge"] = "合并";
        m["Include the current picture ({0} × {1} px)"] = "包含当前图片 ({0} × {1} px)";
        m["Pictures to merge"] = "待合并的图片";
        m["Add pictures..."] = "添加图片...";
        m["Clear list"] = "清空列表";
        m["Add pictures"] = "添加图片";
        m["Vertical"] = "垂直";
        m["Grid layout"] = "网格排列";
        m["Columns"] = "列数";
        m["Spacing (px)"] = "间距 (px)";
        m["Centered"] = "居中";
        m["No pictures added yet."] = "尚未添加图片。";
        m["The merged picture opens as a new picture. The current picture can be included as the first source."] =
            "合并结果会作为新图片打开。当前图片可作为第一个来源包含在内。";
        m["Enter a spacing from 0 to 500 pixels."] = "间距请输入 0 到 500 像素。";
        m["Add at least two pictures to merge."] = "请至少添加两张图片再合并。";
        m["Image"] = "图片";
        m["Colors"] = "颜色";
    }
}

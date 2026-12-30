using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Windows.UI.Text;

namespace Pictelier;

internal static class Ui
{
    // Never translate arbitrary server data even if it matches a label.
    private static string Caption(string text)=>Localize.English&&ReferenceEquals(text,string.IsInterned(text))?Localize.T(text):text;
    public static TextBlock Text(string text,double size=14,bool bold=false,bool muted=false) => new() {
        Text=Caption(text),FontSize=size,FontWeight=bold?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal,
        TextWrapping=TextWrapping.Wrap,Opacity=muted?.69:1,VerticalAlignment=VerticalAlignment.Center };
    public static StackPanel Stack(params UIElement[] children) {
        var s=new StackPanel{Spacing=12};foreach(var item in children)s.Children.Add(item);return s;
    }
    public static StackPanel Row(params UIElement[] children) {
        var s=Stack(children);s.Orientation=Orientation.Horizontal;s.Spacing=8;s.VerticalAlignment=VerticalAlignment.Center;return s;
    }
    public static Border Card(UIElement content) {
        var b=new Border {Child=content,Padding=new Thickness(16),CornerRadius=new CornerRadius(16),BorderThickness=new Thickness(1)};
        void Colors(){
            bool dark=b.ActualTheme==ElementTheme.Dark;
            b.Background=new SolidColorBrush(dark?Windows.UI.Color.FromArgb(174,44,46,51):Windows.UI.Color.FromArgb(214,255,255,255));
            b.BorderBrush=new SolidColorBrush(dark?Windows.UI.Color.FromArgb(30,255,255,255):Windows.UI.Color.FromArgb(24,40,57,84));
        }
        b.ActualThemeChanged+=(_,_)=>Colors();Colors();return b;
    }
    public static FrameworkElement Field(string label,FrameworkElement input,string? hint=null) {
        var field=Stack(Text(label,13,true),input);field.Spacing=6;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input,Caption(label));
        if(!string.IsNullOrEmpty(hint))field.Children.Add(Text(hint,12,false,true));return field;
    }
    public static Button Button(string label,Action click,bool accent=false,string? glyph=null) {
        label=Caption(label);
        var b=new Button { Content=glyph==null?label:Row(new FontIcon{Glyph=glyph,FontSize=15},Text(label)),CornerRadius=new CornerRadius(8),MinHeight=34 };
        if(accent)b.Style=(Style)Application.Current.Resources["AccentButtonStyle"];
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b,label);
        b.Click+=(_,_)=>click();return b;
    }
    public static Button Async(string label,Studio app,Func<Task> click,bool accent=false,string? glyph=null) {
        var b=Button(label,()=>{},accent,glyph);
        b.Click+=async (_,_)=>{b.IsEnabled=false;try{await app.Run(click);}finally{b.IsEnabled=true;}};return b;
    }
    // ScrollViewer can center a capped direct child by its desired text width even
    // when the arranged card is wider. Let a full-width grid center the card instead.
    public static Grid ScrollBody(FrameworkElement content)=>new(){Children={content}};
    public static ScrollViewer Page(string heading,string subtitle,UIElement body,double maxWidth=980) {
        var title=Text(heading,23,true);
        var s=Stack(title);s.MaxWidth=maxWidth;s.Spacing=14;
        // Move the page title into the fixed sheet bar, including nested form changes.
        s.Loaded+=(_,_)=>{
            for(DependencyObject? p=s;p!=null;p=VisualTreeHelper.GetParent(p)){
                if(p is Grid { Tag: "settings-body" })break;
                if(p is not Grid { Tag: TextBlock barTitle })continue;
                barTitle.Text=title.Text;title.Visibility=Visibility.Collapsed;break;
            }
        };
        if(!string.IsNullOrWhiteSpace(subtitle))s.Children.Add(Text(subtitle,14,false,true));
        s.Children.Add(body);s.Margin=new Thickness(21,16,21,24);
        return new ScrollViewer {Content=ScrollBody(s),HorizontalScrollMode=ScrollMode.Disabled,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    }
    public static async Task<BitmapImage> BitmapAsync(byte[] bytes,int decodeWidth=0) {
        using var stream=new InMemoryRandomAccessStream();
        using(var writer=new DataWriter(stream)){writer.WriteBytes(bytes);await writer.StoreAsync();writer.DetachStream();}
        stream.Seek(0);var image=new BitmapImage();if(decodeWidth>0)image.DecodePixelWidth=decodeWidth;await image.SetSourceAsync(stream);return image;
    }
}

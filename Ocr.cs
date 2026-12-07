using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace AgentPointer {
internal sealed class OcrHit {
    public string text;
    public int x,y,left,top,width,height;
    public bool fuzzy;
}
internal sealed class OcrOutput {
    public string language;
    public string observedText;
    public List<OcrHit> lines=new List<OcrHit>();
    public List<OcrHit> matches=new List<OcrHit>();
}
/// <summary>Built-in Windows 10/11 local OCR (Windows.Media.Ocr). Runs in-process on raw BGRA pixels
/// in ~40-80ms with zero cloud image tokens and full Chinese/English bounding boxes.</summary>
internal static class Ocr {
    private static OcrEngine engine;
    private static bool initAttempted;
    private static readonly object engineLock=new object();
    private static OcrEngine GetEngine(){
        lock(engineLock){
            if(!initAttempted){
                initAttempted=true;
                try{
                    engine=OcrEngine.TryCreateFromUserProfileLanguages();
                    if(engine==null){
                        var langs=OcrEngine.AvailableRecognizerLanguages;
                        if(langs!=null&&langs.Count>0)engine=OcrEngine.TryCreateFromLanguage(langs[0]);
                    }
                }catch(Exception){engine=null;}
            }
            return engine;
        }
    }
    internal static bool Available {get{return GetEngine()!=null;}}
    internal static string RecognitionLanguage {get{var active=GetEngine();return active==null?"":active.RecognizerLanguage.LanguageTag;}}
    private static string Normalize(string text){
        if(string.IsNullOrEmpty(text))return "";
        var sb=new StringBuilder(text.Length);
        foreach(char c in text)if(!char.IsWhiteSpace(c))sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }
    /// <summary>Maps common OCR ASCII homoglyphs (5/S, 0/O, 1/l/I/|, 2/Z, 8/B, 9/g/q) for fallback matching on small UI fonts.</summary>
    private static string OcrSkeleton(string normalized){
        if(string.IsNullOrEmpty(normalized))return "";
        var sb=new StringBuilder(normalized.Length);
        foreach(char c in normalized){
            switch(c){
            case 'o':sb.Append('0');break;
            case 'i':case 'l':case '|':sb.Append('1');break;
            case 'z':sb.Append('2');break;
            case 's':sb.Append('5');break;
            case 'b':sb.Append('8');break;
            case 'g':case 'q':sb.Append('9');break;
            default:sb.Append(c);break;
            }
        }
        return sb.ToString();
    }
    private static int EditDistance(string a,int aStart,int aLen,string b){
        int n=aLen,m=b.Length;
        var prev=new int[m+1];var curr=new int[m+1];
        for(int j=0;j<=m;j++)prev[j]=j;
        for(int i=1;i<=n;i++){
            curr[0]=i;
            for(int j=1;j<=m;j++){
                int cost=a[aStart+i-1]==b[j-1]?0:1;
                int del=prev[j]+1,ins=curr[j-1]+1,sub=prev[j-1]+cost;
                curr[j]=del<ins?(del<sub?del:sub):(ins<sub?ins:sub);
            }
            var tmp=prev;prev=curr;curr=tmp;
        }
        return prev[m];
    }
    private static void AddSpanMatch(OcrOutput output,string lineText,IReadOnlyList<OcrWord> words,int[] wordStarts,int[] wordEnds,int startPos,int endPos,int originX,int originY,double invScale,bool fuzzy){
        double mMinX=double.MaxValue,mMinY=double.MaxValue,mMaxX=double.MinValue,mMaxY=double.MinValue;
        for(int i=0;i<words.Count;i++){
            if(wordEnds[i]>startPos&&wordStarts[i]<endPos){
                var wr=words[i].BoundingRect;
                if(wr.X<mMinX)mMinX=wr.X;if(wr.Y<mMinY)mMinY=wr.Y;
                if(wr.X+wr.Width>mMaxX)mMaxX=wr.X+wr.Width;if(wr.Y+wr.Height>mMaxY)mMaxY=wr.Y+wr.Height;
            }
        }
        if(mMinX==double.MaxValue)return;
        int ml=originX+(int)Math.Round(mMinX*invScale),mt=originY+(int)Math.Round(mMinY*invScale);
        int mr=originX+(int)Math.Round(mMaxX*invScale),mb=originY+(int)Math.Round(mMaxY*invScale);
        output.matches.Add(new OcrHit{text=lineText,left=ml,top=mt,width=Math.Max(1,mr-ml),height=Math.Max(1,mb-mt),x=(ml+mr)/2,y=(mt+mb)/2,fuzzy=fuzzy});
    }
    internal static OcrOutput Recognize(Bitmap bitmap,int originX,int originY,string query="",int maxLines=200){
        var eng=GetEngine();
        if(eng==null)throw new Fault("ocr_unavailable","系统未安装可用的 Windows OCR 语言包。");
        // Large or wide windows (e.g. 1920x1080 Chrome pages with sparse number cards) drop small/isolated text in a single pass
        // because Windows.Media.Ocr cannot 2x upscale past MaxImageDimension (~2600px). Split into overlapping ~1000px tiles and merge!
        if(bitmap.Width>1150||bitmap.Height>750){
            return RecognizeTiled(eng,bitmap,originX,originY,query,maxLines);
        }
        // Small horizontal strips (e.g. localized input-box verification crops) benefit greatly from 3x upscaling
        // on 13-16px digits; if a blinking caret merges with the last digit at 3x, fall back to 2x.
        if(bitmap.Width<=900&&bitmap.Height<=240){
            var hi=RecognizeSingle(eng,bitmap,originX,originY,query,maxLines,3.0,true);
            if(!string.IsNullOrEmpty(query)&&hi.matches.Count==0){
                var mid=RecognizeSingle(eng,bitmap,originX,originY,query,maxLines,2.0,true);
                if(mid.matches.Count>0)return mid;
            }
            return hi;
        }
        return RecognizeSingle(eng,bitmap,originX,originY,query,maxLines,2.0,false);
    }
    private static bool DuplicateHit(List<OcrHit> list,OcrHit candidate){
        string cn=Normalize(candidate.text);
        foreach(var h in list){
            if(Math.Abs(h.x-candidate.x)<=24&&Math.Abs(h.y-candidate.y)<=18){
                string hn=Normalize(h.text);
                if(hn==cn||hn.Contains(cn)||cn.Contains(hn))return true;
            }
        }
        return false;
    }
    private static OcrOutput RecognizeTiled(OcrEngine eng,Bitmap bitmap,int originX,int originY,string query,int maxLines){
        int w=bitmap.Width,h=bitmap.Height;
        int cols=w>1150?2:1,rows=h>750?2:1;
        int overlap=60;
        var merged=new OcrOutput{language=eng.RecognizerLanguage!=null?eng.RecognizerLanguage.LanguageTag:""};
        for(int r=0;r<rows;r++){
            int y0=r==0?0:Math.Max(0,h/rows-overlap);
            int y1=r==rows-1?h:Math.Min(h,(r+1)*(h/rows)+overlap);
            for(int c=0;c<cols;c++){
                int x0=c==0?0:Math.Max(0,w/cols-overlap);
                int x1=c==cols-1?w:Math.Min(w,(c+1)*(w/cols)+overlap);
                int tw=x1-x0,th=y1-y0;
                if(tw<16||th<16)continue;
                using(var tile=bitmap.Clone(new Rectangle(x0,y0,tw,th),PixelFormat.Format32bppArgb)){
                    var sub=RecognizeSingle(eng,tile,originX+x0,originY+y0,query,maxLines);
                    foreach(var hit in sub.lines)if(merged.lines.Count<maxLines&&!DuplicateHit(merged.lines,hit))merged.lines.Add(hit);
                    foreach(var hit in sub.matches)if(!DuplicateHit(merged.matches,hit))merged.matches.Add(hit);
                }
            }
        }
        return merged;
    }
    private static OcrOutput RecognizeSingle(OcrEngine eng,Bitmap bitmap,int originX,int originY,string query,int maxLines,double maxUpscale=2.0,bool allowCaretSuffix=false){
        int w=bitmap.Width,h=bitmap.Height;
        // Windows.Media.Ocr is tuned for larger glyphs (~40px+); upscaling 2x-3x when under MaxImageDimension
        // dramatically improves Chinese UI text and small 13-16px input digits.
        int maxDim=(int)OcrEngine.MaxImageDimension;
        double scale=1.0;
        Bitmap source=bitmap;bool disposeSource=false;
        if(maxDim>0&&(w>maxDim||h>maxDim)){
            scale=Math.Min((double)maxDim/w,(double)maxDim/h);
        }else if(maxDim>0){
            double up=Math.Min(maxUpscale,Math.Min((double)maxDim/w,(double)maxDim/h));
            if(up>=1.25)scale=up;
        }
        if(Math.Abs(scale-1.0)>0.01){
            int sw=Math.Max(1,(int)Math.Round(w*scale)),sh=Math.Max(1,(int)Math.Round(h*scale));
            source=new Bitmap(sw,sh,PixelFormat.Format32bppArgb);disposeSource=true;
            using(var g=Graphics.FromImage(source)){g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;g.DrawImage(bitmap,new Rectangle(0,0,sw,sh));}
            w=sw;h=sh;
        }
        try{
            var pixels=new byte[checked(w*h*4)];
            var bits=source.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try{
                for(int y=0;y<h;y++)Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),pixels,y*w*4,w*4);
            }finally{source.UnlockBits(bits);}
            double invScale=1.0/scale;
            string needle=Normalize(query);
            var output=new OcrOutput{language=eng.RecognizerLanguage!=null?eng.RecognizerLanguage.LanguageTag:""};
            IBuffer buffer;
            using(var writer=new DataWriter()){
                writer.WriteBytes(pixels);
                buffer=writer.DetachBuffer();
            }
            using(var soft=SoftwareBitmap.CreateCopyFromBuffer(buffer,BitmapPixelFormat.Bgra8,w,h,BitmapAlphaMode.Ignore)){
                var op=eng.RecognizeAsync(soft);
                using(var done=new ManualResetEventSlim()){
                    op.Completed=(info,status)=>done.Set();
                    if(op.Status==AsyncStatus.Started&&!done.Wait(5000))throw new Fault("ocr_timeout","本地 OCR 识别超时。");
                }
                var result=op.GetResults();
                var obs=new StringBuilder();
                foreach(var line in result.Lines){
                    if(obs.Length<80&&!string.IsNullOrWhiteSpace(line.Text)){if(obs.Length>0)obs.Append(" | ");obs.Append(line.Text.Trim());}
                    var words=line.Words;
                    if(words==null||words.Count==0)continue;
                    double minX=double.MaxValue,minY=double.MaxValue,maxX=double.MinValue,maxY=double.MinValue;
                    var joined=new StringBuilder();
                    var wordStarts=new int[words.Count];
                    var wordEnds=new int[words.Count];
                    for(int i=0;i<words.Count;i++){
                        var wr=words[i].BoundingRect;
                        if(wr.X<minX)minX=wr.X;if(wr.Y<minY)minY=wr.Y;
                        if(wr.X+wr.Width>maxX)maxX=wr.X+wr.Width;if(wr.Y+wr.Height>maxY)maxY=wr.Y+wr.Height;
                        wordStarts[i]=joined.Length;
                        string nw=Normalize(words[i].Text);
                        joined.Append(nw);
                        wordEnds[i]=joined.Length;
                    }
                    int l=originX+(int)Math.Round(minX*invScale),t=originY+(int)Math.Round(minY*invScale);
                    int r=originX+(int)Math.Round(maxX*invScale),b=originY+(int)Math.Round(maxY*invScale);
                    var hit=new OcrHit{text=line.Text,left=l,top=t,width=Math.Max(1,r-l),height=Math.Max(1,b-t),x=(l+r)/2,y=(t+b)/2};
                    if(string.IsNullOrEmpty(needle)&&output.lines.Count<maxLines)output.lines.Add(hit);
                    if(!string.IsNullOrEmpty(needle)){
                        string hay=joined.ToString();
                        int pos=hay.IndexOf(needle,StringComparison.Ordinal);
                        bool exactFound=false;
                        while(pos>=0){
                            exactFound=true;
                            AddSpanMatch(output,line.Text,words,wordStarts,wordEnds,pos,pos+needle.Length,originX,originY,invScale,false);
                            pos=hay.IndexOf(needle,pos+1,StringComparison.Ordinal);
                        }
                        // OCR homoglyph fallback (e.g. 14px "456" read as "4S6", "789" as "78g", "888" as "8B8") for queries of length >= 2.
                        if(!exactFound&&needle.Length>=2){
                            string haySkel=OcrSkeleton(hay),needleSkel=OcrSkeleton(needle);
                            int skelPos=haySkel.IndexOf(needleSkel,StringComparison.Ordinal);
                            while(skelPos>=0){
                                exactFound=true;
                                AddSpanMatch(output,line.Text,words,wordStarts,wordEnds,skelPos,skelPos+needleSkel.Length,originX,originY,invScale,true);
                                skelPos=haySkel.IndexOf(needleSkel,skelPos+1,StringComparison.Ordinal);
                            }
                            // In localized input strips, zh-Hans-CN OCR can merge the blinking caret '|' with the final digit
                            // (e.g. "456|" -> "45司"). Accept an exact prefix of length >= 2 followed by a merged glyph when allowCaretSuffix=true.
                            if(!exactFound&&allowCaretSuffix&&needleSkel.Length>=3){
                                string prefix=needleSkel.Substring(0,needleSkel.Length-1);
                                int cp=haySkel.IndexOf(prefix,StringComparison.Ordinal);
                                if(cp>=0&&cp+prefix.Length<haySkel.Length){
                                    exactFound=true;
                                    AddSpanMatch(output,line.Text,words,wordStarts,wordEnds,cp,Math.Min(haySkel.Length,cp+needleSkel.Length),originX,originY,invScale,true);
                                }
                            }
                        }
                        // Tolerate 1 OCR character drop/substitution for queries of length >= 4 (common on small CJK UI fonts).
                        if(!exactFound&&needle.Length>=4&&hay.Length>=needle.Length-1){
                            int bestDist=int.MaxValue,bestStart=-1,bestLen=0;
                            int maxDist=needle.Length>=7?2:1;
                            for(int len=Math.Max(1,needle.Length-1);len<=Math.Min(hay.Length,needle.Length+1);len++){
                                for(int s=0;s+len<=hay.Length;s++){
                                    int d=EditDistance(hay,s,len,needle);
                                    if(d<=maxDist&&d<bestDist){bestDist=d;bestStart=s;bestLen=len;}
                                }
                            }
                            if(bestStart>=0)AddSpanMatch(output,line.Text,words,wordStarts,wordEnds,bestStart,bestStart+bestLen,originX,originY,invScale,true);
                        }
                    }
                }
                output.observedText=obs.Length>80?obs.ToString(0,80):obs.ToString();
            }
            return output;
        }finally{if(disposeSource)source.Dispose();}
    }
}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

// 4레인 VR 리듬게임: 레인 0,1 = 왼손(바깥,안쪽), 레인 2,3 = 오른손(안쪽,바깥). 판정선은 긴 한 줄 하나.
// 빈 GameObject에 붙여서 사용. 씬에 OVRCameraRig가 있어야 함.
// 대기 화면(오른쪽 컨트롤러): A = 시작(튜토리얼 -> 본 게임), B = 입력 방식 바꾸기, 썸스틱 누르기 = 참가자 번호 +1,
// 썸스틱 위로 = 노래(난이도) 바꾸기, 썸스틱 아래로 = 범위 설정(양손 동시에 원 그리기 10초)
// Button: 왼손 검지=레인0, 왼손 중지(그립)=레인1, 오른손 중지(그립)=레인2, 오른손 검지=레인3
// Wrist/Arm: 타격 순간의 손 좌우 위치가 (범위 설정 원의 중심 기준) 왼쪽/오른쪽 어디인지로 레인을 정함
public class RhythmGame : MonoBehaviour
{
    public enum InputMode
    {
        Button,
        Wrist,
        Arm
    }

    public enum TrailStyle
    {
        Off,
        Dots,
        Line,
        Both
    }

    private enum State
    {
        Idle,
        Running,
        Finished,
        Calib
    }

    [Serializable]
    public class SongSlot
    {
        public string title="Song";      // 화면 표시용 영문 제목
        public AudioClip clip;           // 음원
        public TextAsset chart;          // 한 줄에 노트 하나: 시각(초, 음원 시작 기준)  [레인 0~3]. #으로 시작하면 주석
        public Material skybox;          // 이 곡의 배경(Skybox/Panoramic 머티리얼). 비우면 기본 배경
    }

    private class Chart
    {
        public string name;
        public string title;
        public double[] time;
        public int[] lane;
        public int[] midi;
        public AudioClip clip;
    }

    private class Hand
    {
        public OVRInput.Controller ctrl;
        public int id;                  // 0 왼손, 1 오른손
        public bool hasPrev;
        public Vector3 prevPos;
        public float linSpeed;
        public float angSpeed;
        public Vector3 velDir;
        public Vector3 rel;             // 머리 기준(좌우 방향 맞춘) 손 위치
        public float u;                 // 레인 좌표: 0 = 범위 중심, +-1 = 레인 중심
        public float axisFrac;          // 각속도 중 좌우 축(손목 꺾기) 성분 비율
        public int swState;             // 0 대기, 1 추적(최대 속도 찾는 중), 2 재장전 대기
        public float peakVal;
        public double peakTime;
        public Vector3 peakDir;
        public float peakU;
        public float[] uh=new float[24];   // 최근 레인 좌표 기록(타격 순간 전후의 좌우 위치를 보기 위해)
        public double[] th=new double[24];
        public int hn;
        public Vector3 lastDir;
        public double lastAcceptReal=-1e9;
        public double lastHitReal=-1e9;
        public bool hasCalib;
        public float sx;
        public float sy;
        public float sz;
        public float d;
        public float cx=-0.2f;
        public float cy=-0.25f;
        public bool homeSet;
        public float homeCx;
        public float dy;                // 범위 설정 원 중심 대비 손 높이(m)
        public float halfW=0.2f;
    }

    [Header("Session")]
    [SerializeField] private int participantId=1;
    [SerializeField] private InputMode mode=InputMode.Button;

    [Header("Chart")]
    [SerializeField] private float bpm=100f;
    [SerializeField] private float leadIn=2f;
    [SerializeField] private float countdown=3f;
    [SerializeField] private bool hitSound=true;       // Hit일 때만 짧은 타격음(Miss/Extra는 소리 없음)
    [SerializeField] private float hitSoundVolume=0.7f;
    [SerializeField] private AudioClip hitSoundClip;   // 직접 만든 타격음 파일(비우면 기본 틱 소리)
    [SerializeField] private float audioOffset=-0.12f; // 소리가 늦게 들리면 더 음수(초)로

    [Header("Look")]
    [SerializeField] private Material baseMaterial; // URP Unlit 머티리얼을 지정(없으면 분홍색으로 보임)

    [Header("Background (Skybox/Panoramic 머티리얼, Image Type = 180 Degrees)")]
    [SerializeField] private Material defaultSkybox; // 곡 배경을 지정 안 했을 때 쓸 배경(비우면 시작할 때의 씬 배경을 기억해서 사용)
    [SerializeField] private Material easySkybox;    // 쉬움(작은 별)

    [Header("Songs (쉬움 = 작은 별은 내장. 중간/어려움은 음원 + 채보 파일 지정)")]
    [SerializeField] private SongSlot mediumSong=new SongSlot(); // Summer
    [SerializeField] private SongSlot hardSong=new SongSlot();   // 라 캄파넬라

    [Header("Layout")]
    [SerializeField] private float distance=1.3f;     // 판정선까지 거리(m)
    [SerializeField] private float lineHeight=-0.4f;  // 눈높이 대비 판정선 높이(m)
    [SerializeField] private float fallHeight=1f;     // 노트가 떨어지기 시작하는 높이(m)
    [SerializeField] private float fallTime=1.5f;     // 떨어지는 데 걸리는 시간(초)
    [SerializeField] private float laneGap=0.22f;     // 레인 사이 간격(m)
    [SerializeField] private TrailStyle trailStyle=TrailStyle.Dots; // 대기 화면에서 왼쪽 썸스틱 누르면 순환: Off/Dots/Line(흰 선)/Both
    [SerializeField] private int trailDots=8;         // 커서가 지나온 자리를 남기는 점 개수(0 = 끔, 최대 16). 점 하나는 약 3프레임(0.04초) 간격
    [SerializeField] private bool homeCapture=true;   // 카운트다운 중 양손을 편하게 둔 자리를 기준(좌우 가운데)으로 삼음
    [SerializeField] private float homeSeconds=1f;    // 카운트다운 마지막 이 시간(초) 동안의 손 위치를 평균
    [SerializeField] private float cursorGain=1.5f;   // 손이 1 m 움직일 때 화면 커서가 움직이는 거리(m). 클수록 커서가 빠르고 레인 중심까지 손을 덜 움직여도 됨

    [Header("Judge")]
    [SerializeField] private float hitWindow=0.15f;   // 판정 창 +-(초)

    [Header("Lane (Wrist/Arm: 타격 순간 손의 좌우 위치로 레인 결정)")]
    [SerializeField] private float laneScale=1f;      // 레인 중심까지의 손 이동 거리 = 범위 반폭 x 이 값(작을수록 화면 커서가 빨리 움직임)
    [SerializeField] private float followTime=0.6f;       // 화면(판정선)이 머리를 따라올 때의 느긋함(초). 클수록 천천히 따라옴
    [SerializeField] private float followDeadDeg=10f;     // 머리를 이 각도(도) 안에서 움직일 때는 화면이 가만히 있음
    [SerializeField] private float followDeadPos=0.06f;   // 머리 위치가 이 거리(m) 안에서 움직일 때는 화면이 가만히 있음
    [SerializeField] private float laneEndZone=0.15f;     // 확정 순간 손 위치가 중앙에서 이만큼(u) 벗어나면 그쪽 레인으로 판정
    [SerializeField] private float laneDeadZone=0.25f; // 범위 중심에서 이 값(레인 중심 거리 대비)보다 가까우면 레인 불명(Dead)
    [SerializeField] private float wristAxisRatio=0f; // Wrist: 각속도 중 손목 꺾는 축 성분이 이 비율 이상일 때만 인정(0 = 끔)

    [Header("Wrist")]
    [SerializeField] private float angularThreshold=8f; // rad/s
    [SerializeField] private float rearmRatio=0.5f;     // 임계값의 이 비율 아래로 내려가야 다시 감지
    [SerializeField] private float cooldown=0.2f;

    [Header("Swing (Wrist/Arm 공통: 속도가 최대인 순간 = 타격 순간)")]
    [SerializeField] private float peakDrop=0.7f;           // 최대 속도의 이 비율 아래로 떨어지면 타격 확정
    [SerializeField] private float swingTimeout=0.25f;      // 최대 속도 이후 이 시간(초)이 지나면 확정
    [SerializeField] private bool armDownOnly=true;          // Arm: 아래로 내려치는 스트로크만 인정(올리는/되돌리는 동작 무시)
    [SerializeField] private float downFrac=0.35f;           // 속도 중 아래 성분 비율이 이 값 이상이면 '내려침'(사선으로 휘둘러도 인정되도록 낮춤)
    [SerializeField] private float returnDot=-0.3f;          // Wrist: 직전 타격과 방향이 이만큼 반대면 되돌림으로 무시
    [SerializeField] private float returnWindow=0.8f;        // Wrist: 되돌림 판단 시간(초)
    [SerializeField] private float armSpeedThreshold=1.2f;  // Arm 모드 시작 임계값(m/s)
    [SerializeField] private float expireMargin=0.2f;       // Wrist/Arm은 확정이 늦으므로 놓침 판정을 이만큼 미룸(초)

    [Header("Flow (범위 설정 -> 튜토리얼 -> 본 게임)")]
    [SerializeField] private bool requireCalib=true;   // 범위 설정이 없으면 A버튼이 범위 설정부터 시작
    [SerializeField] private bool useTutorial=true;    // 모드/참가자가 바뀌면 첫 판은 튜토리얼(8노트)
    [SerializeField] private float calibCountdown=3f;
    [SerializeField] private float calibTime=10f;
    [SerializeField] private float hudSize=0.012f;     // 안내 글자 크기

    private const int PoolSize=64;
    private const int TrailMax=16;
    private const int TrailStep=3;
    private const int HistLen=64;
    private static readonly int[] AutoLane={1,2,0,3,2,1,3,0};
    private static readonly int[] TutorialLane={0,3,1,2,0,3,2,1};
    private static readonly int[] LaneMidi={60,64,67,72};

    private State state=State.Idle;
    private Hand[] hands=new Hand[2];
    private Chart tutorialChart;
    private Chart[] charts=new Chart[3];   // 0 쉬움, 1 중간, 2 어려움
    private int diff;
    private Chart runChart;
    private double[] noteTime;
    private int[] noteLane;
    private int[] noteMidi;
    private int noteCount;
    private bool isTutorial;
    private bool tutorialDone;
    private int calibId=-1;
    private double calibZero;
    private List<Vector3>[] calibSamples=new List<Vector3>[2];
    private StringBuilder calibLog=new StringBuilder();
    private List<Vector3>[] relList=new List<Vector3>[2];
    private TextMesh hud;
    private MeshRenderer hudRend;
    private GameObject hudPanel;
    private TextMesh accText;
    private MeshRenderer accRend;
    private GameObject accPanel;
    private string hudLast="";
    private AudioSource songSource;
    private AudioSource hitSource;
    private AudioClip hitClip;
    private byte[] result; // 0 아직, 1 명중, 2 놓침
    private int[] noteSlot;
    private int visStart;
    private GameObject line;
    private Renderer lineRend;
    private GameObject[] guides=new GameObject[4];
    private GameObject[] cursors=new GameObject[2];
    private Renderer[] cursorRend=new Renderer[2];
    private LineRenderer[] trailLine=new LineRenderer[2];
    private List<float>[] homeX=new List<float>[2];
    private List<float>[] homeY=new List<float>[2];
    private bool homeDone;
    private double runT;
    private GameObject[][] trailObj=new GameObject[2][];
    private Renderer[][] trailRend=new Renderer[2][];
    private Vector3[][] trailHist=new Vector3[2][];
    private int[] trailN=new int[2];
    private GameObject[] slotObj=new GameObject[PoolSize];
    private Renderer[] slotRend=new Renderer[PoolSize];
    private Color[] slotCol=new Color[PoolSize];
    private int[] slotOwner=new int[PoolSize];
    private Dictionary<int,AudioClip> clips=new Dictionary<int,AudioClip>();
    private AudioSource[] pool;
    private int poolIdx;
    private int nextAudio;
    private double zeroReal;
    private double zeroDsp;
    private Vector3 lineCenter;
    private bool layoutLocked;
    private float lockedYaw;
    private Vector3 lineRight=Vector3.right;
    private Vector3 lineFwd=Vector3.forward;
    private StringBuilder judgeLog=new StringBuilder();
    private StringBuilder posLog=new StringBuilder();
    private float flashUntil;
    private Color flashColor=Color.white;
    private int hits;
    private int misses;
    private int extras;
    private int wrongLanes;
    private bool poolWarned;

    private void Awake()
    {
        hands[0]=new Hand();
        hands[0].ctrl=OVRInput.Controller.LTouch;
        hands[0].id=0;
        hands[0].cx=-0.2f;
        hands[1]=new Hand();
        hands[1].ctrl=OVRInput.Controller.RTouch;
        hands[1].id=1;
        hands[1].cx=0.2f;
        for(int i=0;i<PoolSize;i++) slotOwner[i]=-1;
        if(defaultSkybox==null) defaultSkybox=RenderSettings.skybox;
        BuildChart();
        BuildObjects();
        BuildAudio();
        BuildHud();
        ApplySkybox();
        Debug.Log("[Rhythm] 로그 저장 위치: "+Application.persistentDataPath);
    }

    // ---- 채보 ----

    // 작은 별 선율의 높이를 레인으로: 도=0, 레/미=1, 파=2, 솔/라=3 (낮은 음은 왼쪽, 높은 음은 오른쪽)
    private static int TwinkleLane(int midi)
    {
        if(midi<=60) return 0;
        if(midi<=64) return 1;
        if(midi<=65) return 2;
        return 3;
    }

    // 작은 별: 7음 x 6구절, 각 구절 8박(마지막 음은 2분음표)
    private void BuildChart()
    {
        int[][] ph=
        {
            new int[]{60,60,67,67,69,69,67},
            new int[]{65,65,64,64,62,62,60},
            new int[]{67,67,65,65,64,64,62},
            new int[]{67,67,65,65,64,64,62},
            new int[]{60,60,67,67,69,69,67},
            new int[]{65,65,64,64,62,62,60}
        };
        List<double> times=new List<double>();
        List<int> midis=new List<int>();
        List<int> lanes=new List<int>();
        for(int p=0;p<ph.Length;p++)
        {
            for(int k=0;k<7;k++)
            {
                double beat=p*8+k;
                times.Add(leadIn+beat*60.0/bpm);
                midis.Add(ph[p][k]);
                lanes.Add(TwinkleLane(ph[p][k]));
            }
        }
        Chart easy=new Chart();
        easy.name="Easy";
        easy.title="Twinkle Twinkle";
        easy.time=times.ToArray();
        easy.midi=midis.ToArray();
        easy.lane=lanes.ToArray();
        charts[0]=easy;
        charts[1]=MakeSongChart("Medium",mediumSong);
        charts[2]=MakeSongChart("Hard",hardSong);

        // 튜토리얼: 네 레인을 두 번씩 연습(왼손, 오른손 번갈아)
        Chart tut=new Chart();
        tut.name="Tutorial";
        tut.title="Warm-up";
        tut.time=new double[TutorialLane.Length];
        tut.lane=new int[TutorialLane.Length];
        tut.midi=new int[TutorialLane.Length];
        for(int i=0;i<TutorialLane.Length;i++)
        {
            tut.time[i]=leadIn+i*60.0/bpm;
            tut.lane[i]=TutorialLane[i];
            tut.midi[i]=LaneMidi[TutorialLane[i]];
        }
        tutorialChart=tut;
        diff=0;
    }

    // 채보 파일: 한 줄에 "시각[레인]". 레인이 없거나 숫자가 아니면(ex: Audacity 라벨 내보내기) 자동 배치
    private Chart MakeSongChart(string name,SongSlot s)
    {
        if(s==null || s.clip==null || s.chart==null) return null;
        List<KeyValuePair<double,int>> v=new List<KeyValuePair<double,int>>();
        string[] lines=s.chart.text.Split('\n');
        int idx=0;
        for(int i=0;i<lines.Length;i++)
        {
            string ln=lines[i].Trim();
            if(ln.Length==0 || ln[0]=='#') continue;
            string[] tok=ln.Split(new char[]{'\t',' ',','},StringSplitOptions.RemoveEmptyEntries);
            double x;
            if(tok.Length==0 || !double.TryParse(tok[0],NumberStyles.Float,CultureInfo.InvariantCulture,out x)) continue;
            int lane=AutoLane[idx%AutoLane.Length];
            int parsed;
            if(tok.Length>1 && tok[1].IndexOf('.')<0 && int.TryParse(tok[1],out parsed) && parsed>=0 && parsed<=3) lane=parsed;
            v.Add(new KeyValuePair<double,int>(leadIn+x,lane));
            idx++;
        }
        if(v.Count==0) return null;
        v.Sort((a,b)=>a.Key.CompareTo(b.Key));
        Chart c=new Chart();
        c.name=name;
        c.title=s.title;
        c.clip=s.clip;
        c.time=new double[v.Count];
        c.lane=new int[v.Count];
        for(int i=0;i<v.Count;i++)
        {
            c.time[i]=v[i].Key;
            c.lane[i]=v[i].Value;
        }
        Debug.Log("[Rhythm] 채보 불러옴 "+name+" "+s.title+" notes="+v.Count);
        return c;
    }

    private void NextDiff()
    {
        for(int k=1;k<=3;k++)
        {
            int d=(diff+k)%3;
            if(charts[d]!=null)
            {
                diff=d;
                break;
            }
        }
        ApplySkybox();
        Debug.Log("[Rhythm] song="+charts[diff].name+" "+charts[diff].title+" notes="+charts[diff].time.Length);
    }

    // ---- object ----

    private void ApplyMaterial(Renderer r)
    {
        if(baseMaterial!=null)
        {
            r.sharedMaterial=baseMaterial;
            return;
        }
        Shader sh=Shader.Find("Universal Render Pipeline/Unlit");
        if(sh!=null) r.material=new Material(sh);
        else Debug.LogError("[Rhythm] Base Material을 Inspector에 지정하세요(URP Unlit)");
    }

    private GameObject MakeCube(Vector3 scale)
    {
        GameObject g=GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(g.GetComponent<Collider>());
        g.transform.localScale=scale;
        ApplyMaterial(g.GetComponent<Renderer>());
        return g;
    }

    private static Color HandColor(int hand)
    {
        return hand==0?new Color(0.3f,0.7f,1f):new Color(1f,0.6f,0.2f);
    }

    private float LaneX(int lane)
    {
        return (lane-1.5f)*laneGap;
    }

    private void BuildObjects()
    {
        line=MakeCube(new Vector3(laneGap*4f+0.2f,0.03f,0.03f));
        lineRend=line.GetComponent<Renderer>();
        for(int i=0;i<4;i++)
        {
            guides[i]=MakeCube(new Vector3(0.006f,fallHeight,0.006f));
            guides[i].GetComponent<Renderer>().material.color=new Color(0.3f,0.3f,0.3f);
            guides[i].SetActive(false);
        }
        for(int k=0;k<2;k++)
        {
            cursors[k]=MakeCube(new Vector3(0.06f,0.06f,0.06f));
            cursorRend[k]=cursors[k].GetComponent<Renderer>();
            cursors[k].SetActive(false);
            trailObj[k]=new GameObject[TrailMax];
            trailRend[k]=new Renderer[TrailMax];
            trailHist[k]=new Vector3[HistLen];
            GameObject lg=new GameObject("TrailLine"+k);
            trailLine[k]=lg.AddComponent<LineRenderer>();
            trailLine[k].useWorldSpace=true;
            trailLine[k].positionCount=0;
            trailLine[k].widthMultiplier=0.012f;
            trailLine[k].widthCurve=new AnimationCurve(new Keyframe(0f,1f),new Keyframe(1f,0.15f));
            trailLine[k].numCapVertices=2;
            trailLine[k].shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            trailLine[k].receiveShadows=false;
            Material lm=null;
            if(baseMaterial!=null) lm=new Material(baseMaterial);
            else
            {
                Shader lsh=Shader.Find("Universal Render Pipeline/Unlit");
                if(lsh!=null) lm=new Material(lsh);
            }
            if(lm!=null)
            {
                lm.color=Color.white;
                trailLine[k].material=lm;
            }
            trailLine[k].enabled=false;
            for(int j=0;j<TrailMax;j++)
            {
                trailObj[k][j]=MakeCube(new Vector3(0.03f,0.03f,0.03f));
                trailRend[k][j]=trailObj[k][j].GetComponent<Renderer>();
                trailObj[k][j].SetActive(false);
            }
        }
        for(int i=0;i<PoolSize;i++)
        {
            slotObj[i]=MakeCube(new Vector3(laneGap*0.8f,0.04f,0.04f));
            slotRend[i]=slotObj[i].GetComponent<Renderer>();
            slotObj[i].SetActive(false);
            slotCol[i]=Color.clear;
        }
    }

    // ---- sound ----

    private AudioClip MakeTone(int midi)
    {
        int sr=AudioSettings.outputSampleRate;
        int n=(int)(sr*0.9f);
        float[] d=new float[n];
        float f=440f*Mathf.Pow(2f,(midi-69)/12f);
        for(int i=0;i<n;i++)
        {
            float t=(float)i/sr;
            float env=Mathf.Min(1f,t/0.005f)*Mathf.Exp(-t*4f);
            float s=Mathf.Sin(2f*Mathf.PI*f*t)+0.5f*Mathf.Sin(4f*Mathf.PI*f*t)*Mathf.Exp(-t*6f)+0.25f*Mathf.Sin(6f*Mathf.PI*f*t)*Mathf.Exp(-t*9f);
            d[i]=0.25f*s*env;
        }
        AudioClip c=AudioClip.Create("n"+midi,n,1,sr,false);
        c.SetData(d,0);
        return c;
    }

    private AudioClip MakeHitClip()
    {
        int sr=AudioSettings.outputSampleRate;
        int n=(int)(sr*0.12f);
        float[] d=new float[n];
        for(int i=0;i<n;i++)
        {
            float t=(float)i/sr;
            float env=Mathf.Min(1f,t/0.002f)*Mathf.Exp(-t*45f);
            d[i]=0.6f*env*(Mathf.Sin(2f*Mathf.PI*1760f*t)+0.5f*Mathf.Sin(2f*Mathf.PI*3520f*t));
        }
        AudioClip c=AudioClip.Create("hit",n,1,sr,false);
        c.SetData(d,0);
        return c;
    }

    private void AddClips(int[] midis)
    {
        for(int i=0;i<midis.Length;i++)
        {
            if(!clips.ContainsKey(midis[i])) clips[midis[i]]=MakeTone(midis[i]);
        }
    }

    private void BuildAudio()
    {
        AddClips(charts[0].midi);
        AddClips(tutorialChart.midi);
        pool=new AudioSource[4];
        for(int i=0;i<pool.Length;i++)
        {
            pool[i]=gameObject.AddComponent<AudioSource>();
            pool[i].playOnAwake=false;
            pool[i].spatialBlend=0f;
        }
        songSource=gameObject.AddComponent<AudioSource>();
        songSource.playOnAwake=false;
        songSource.spatialBlend=0f;
        hitSource=gameObject.AddComponent<AudioSource>();
        hitSource.playOnAwake=false;
        hitSource.spatialBlend=0f;
        hitClip=hitSoundClip!=null?hitSoundClip:MakeHitClip();
        if(FindFirstObjectByType<AudioListener>()==null)
        {
            Transform h=GetHead();
            if(h!=null) h.gameObject.AddComponent<AudioListener>();
            Debug.LogWarning("[Rhythm] AudioListener가 없어 추가함");
        }
        AudioListener.volume=1f;
        AudioListener.pause=false;
        int bufLen,bufNum;
        AudioSettings.GetDSPBufferSize(out bufLen,out bufNum);
        Debug.Log("[Rhythm] 오디오 버퍼="+bufLen+"x"+bufNum+" (지연 약 "+F(1000.0*bufLen*bufNum/AudioSettings.outputSampleRate)+"ms)");
        Debug.Log("[Rhythm] 오디오 sampleRate="+AudioSettings.outputSampleRate+" clips="+clips.Count+" listeners="+FindObjectsByType<AudioListener>(FindObjectsSortMode.None).Length+" audioOffset="+audioOffset);
    }

    private Transform headCache;

    private Transform GetHead()
    {
        if(headCache!=null) return headCache;
        OVRCameraRig rig=FindFirstObjectByType<OVRCameraRig>();
        if(rig!=null && rig.centerEyeAnchor!=null) headCache=rig.centerEyeAnchor;
        else if(Camera.main!=null) headCache=Camera.main.transform;
        return headCache;
    }

    // 판정선과 레인 위치를 머리 방향 기준으로 배치(대기 중에는 매 프레임 따라오고, 게임 시작 때 고정)
    private bool layoutInit;
    private float layoutYaw;
    private Vector3 layoutHeadPos;

    // 판정선과 레인 위치를 머리 방향 기준으로 배치. 화면이 머리에 딱 붙어 다니면 어지러우니, 머리가 조금 움직일 때는 가만히 있고 크게 돌릴 때만 천천히 따라옴
    private void PlaceLayout()
    {
        Transform head=GetHead();
        if(head==null) return;
        float hy=head.eulerAngles.y;
        if(!layoutInit)
        {
            layoutYaw=hy;
            layoutHeadPos=head.position;
            layoutInit=true;
        }
        else
        {
            float k=1f-Mathf.Exp(-Time.unscaledDeltaTime/Mathf.Max(0.05f,followTime));
            float diff=Mathf.DeltaAngle(layoutYaw,hy);
            float excess=Mathf.Abs(diff)-followDeadDeg;
            if(excess>0f) layoutYaw+=Mathf.Sign(diff)*excess*k;
            Vector3 dp=head.position-layoutHeadPos;
            float dh=new Vector2(dp.x,dp.z).magnitude;
            if(dh>followDeadPos || Mathf.Abs(dp.y)>followDeadPos) layoutHeadPos=Vector3.Lerp(layoutHeadPos,head.position,k);
        }
        Quaternion yawQ=Quaternion.Euler(0f,layoutYaw,0f);
        lineFwd=yawQ*Vector3.forward;
        lineRight=yawQ*Vector3.right;
        lineCenter=layoutHeadPos+lineFwd*distance+Vector3.up*lineHeight;
        line.transform.position=lineCenter;
        line.transform.rotation=Quaternion.LookRotation(lineFwd);
    }

    // 지금 선택된 곡의 배경으로 교체. 지정한 material이 없으면 기본 배경
    private void ApplySkybox()
    {
        Material sky=defaultSkybox;
        if(diff==0 && easySkybox!=null) sky=easySkybox;
        else if(diff==1 && mediumSong.skybox!=null) sky=mediumSong.skybox;
        else if(diff==2 && hardSong.skybox!=null) sky=hardSong.skybox;
        if(sky==null || RenderSettings.skybox==sky) return;
        RenderSettings.skybox=sky;
        DynamicGI.UpdateEnvironment();
    }

    private void StartRun()
    {
        if(GetHead()==null)
        {
            Debug.LogError("[Rhythm] 카메라(OVRCameraRig)를 찾지 못함");
            return;
        }
        EnsureCalib();
        PlaceLayout();
        isTutorial=useTutorial && !tutorialDone;
        runChart=isTutorial?tutorialChart:charts[diff];
        noteTime=runChart.time;
        noteLane=runChart.lane;
        noteMidi=runChart.midi;
        noteCount=noteTime.Length;
        result=new byte[noteCount];
        noteSlot=new int[noteCount];
        for(int i=0;i<noteCount;i++) noteSlot[i]=-1;
        for(int i=0;i<PoolSize;i++)
        {
            slotOwner[i]=-1;
            slotObj[i].SetActive(false);
        }
        visStart=0;
        poolWarned=false;
        homeDone=false;
        runT=-countdown;
        for(int k=0;k<2;k++)
        {
            homeX[k]=new List<float>();
            homeY[k]=new List<float>();
            hands[k].homeSet=false;
        }
        judgeLog=new StringBuilder();
        posLog=new StringBuilder();
        for(int k=0;k<2;k++)
        {
            relList[k]=new List<Vector3>();
            Hand h=hands[k];
            h.swState=0;
            h.hasPrev=false;
            h.hn=0;
            h.lastHitReal=-1e9;
            h.lastAcceptReal=-1e9;
        }
        hits=0;
        misses=0;
        extras=0;
        wrongLanes=0;
        nextAudio=0;
        poolIdx=0;
        double nowReal=Time.unscaledTimeAsDouble;
        double nowDsp=AudioSettings.dspTime;
        zeroReal=nowReal+countdown;
        zeroDsp=nowDsp+countdown;
        layoutLocked=false;
        if(runChart.clip!=null)
        {
            songSource.Stop();
            songSource.clip=runChart.clip;
            songSource.PlayScheduled(zeroDsp+leadIn+audioOffset); // 음원 시작 = 채보 시간 0 (노트 시각은 leadIn+onset)
        }
        else PlayTestBeep();
        state=State.Running;
        Debug.Log("[Rhythm] 시작 participant="+participantId+" mode="+mode+" chart="+runChart.name+" phase="+(isTutorial?"tutorial":"main")+" notes="+noteCount);
    }

    private void Update()
    {
        UpdateHands();
        if(state==State.Calib)
        {
            UpdateCalib();
            UpdateVisuals();
            return;
        }
        if(state!=State.Running)
        {
            // 오른쪽 B버튼(또는 왼쪽 X) = 입력 방식 바꾸기, 오른쪽 썸스틱 누르기(또는 왼쪽 Y) = 참가자 번호 +1
            if(OVRInput.GetDown(OVRInput.Button.Two,OVRInput.Controller.RTouch) || OVRInput.GetDown(OVRInput.Button.Three,OVRInput.Controller.LTouch))
            {
                mode=(InputMode)(((int)mode+1)%3);
                tutorialDone=false;
                Debug.Log("[Rhythm] mode="+mode);
            }
            if(OVRInput.GetDown(OVRInput.Button.PrimaryThumbstick,OVRInput.Controller.RTouch) || OVRInput.GetDown(OVRInput.Button.Four,OVRInput.Controller.LTouch))
            {
                participantId++;
                tutorialDone=false;
                Debug.Log("[Rhythm] participant="+participantId);
            }
            // 왼쪽 썸스틱 누르기 = 트레일 모양 바꾸기(없음/점/흰 선/둘 다)
            if(OVRInput.GetDown(OVRInput.Button.PrimaryThumbstick,OVRInput.Controller.LTouch))
            {
                trailStyle=(TrailStyle)(((int)trailStyle+1)%4);
                Debug.Log("[Rhythm] trail="+trailStyle);
            }
            // 오른쪽 썸스틱 위로 = 노래(난이도) 바꾸기
            if(OVRInput.GetDown(OVRInput.Button.PrimaryThumbstickUp,OVRInput.Controller.RTouch)) NextDiff();
            // 오른쪽 썸스틱 아래로 = 범위 설정(다시 하기 포함)
            if(OVRInput.GetDown(OVRInput.Button.PrimaryThumbstickDown,OVRInput.Controller.RTouch)) StartCalib();
            if(state!=State.Calib && OVRInput.GetDown(OVRInput.Button.One,OVRInput.Controller.RTouch))
            {
                EnsureCalib();
                if(requireCalib && !(hands[0].hasCalib && hands[1].hasCalib)) StartCalib();
                else StartRun();
            }
            if(state!=State.Running) PlaceLayout();
            UpdateVisuals();
            return;
        }
        double now=Time.unscaledTimeAsDouble;
        double t=now-zeroReal;
        runT=t;
        // 카운트다운 동안은 판정선이 시선을 따라오다가, 마지막 homeSeconds(손 위치 기준을 잡는 구간)부터 고정
        if(!layoutLocked)
        {
            if(t>=-homeSeconds)
            {
                layoutLocked=true;
                Transform lh=GetHead();
                if(lh!=null) lockedYaw=layoutYaw-Mathf.DeltaAngle(lh.localEulerAngles.y,lh.eulerAngles.y);
                Debug.Log("[Rhythm] 레이아웃 고정 yaw="+F(lockedYaw));
            }
            else PlaceLayout();
        }
        LogPosition(t);
        if(!homeDone) UpdateHome(t);
        ScheduleAudio(t);
        UpdateNotes(t);
        if(mode==InputMode.Button) PollButtons(t);
        else
        {
            for(int k=0;k<2;k++)
            {
                double hr;
                int ln;
                if(PollHand(hands[k],now,out hr,out ln))
                {
                    double jt=hr-zeroReal;
                    if(jt>=0) Judge(jt,ln,k); // 카운트다운 중 입력은 무시
                }
            }
        }
        ExpireMisses(t);
        UpdateVisuals();
        if(t>noteTime[noteCount-1]+1.5) EndRun();
    }

    // 카운트다운 마지막 구간에서 양손이 가만히 있던 자리를 기준(좌우 가운데, 높이 중심)으로 삼음.
    // 범위 설정 원의 중심과 실제로 손을 두는 자리가 다를 수 있어서(특히 한쪽 손) 레인 이동량이 한쪽 레인에 쏠리는 것을 막음
    private void UpdateHome(double t)
    {
        if(!homeCapture)
        {
            homeDone=true;
            return;
        }
        if(t>=-homeSeconds && t<0)
        {
            for(int k=0;k<2;k++)
            {
                if(hands[k].linSpeed<0.4f)
                {
                    homeX[k].Add(hands[k].rel.x);
                    homeY[k].Add(hands[k].rel.y);
                }
            }
        }
        else if(t>=0)
        {
            homeDone=true;
            for(int k=0;k<2;k++)
            {
                if(homeX[k].Count>=10)
                {
                    homeX[k].Sort();
                    homeY[k].Sort();
                    hands[k].cx=homeX[k][homeX[k].Count/2];
                    hands[k].cy=homeY[k][homeY[k].Count/2];
                    hands[k].homeCx=hands[k].cx;
                    hands[k].homeSet=true;
                }
            }
            Debug.Log("[Rhythm] home L="+(hands[0].homeSet?F(hands[0].cx*100f):"none")+"cm R="+(hands[1].homeSet?F(hands[1].cx*100f):"none")+"cm n="+homeX[0].Count+"/"+homeX[1].Count);
        }
    }

    // 시작할 때 소리가 나는지 확인용 짧은 비프(카운트다운 시작 시점)
    private void PlayTestBeep()
    {
        if(pool==null || clips.Count==0) return;
        foreach(KeyValuePair<int,AudioClip> kv in clips)
        {
            pool[3].clip=kv.Value;
            pool[3].Play();
            Debug.Log("[Rhythm] 테스트 비프 midi="+kv.Key+" isPlaying="+pool[3].isPlaying);
            break;
        }
    }

    private void ScheduleAudio(double t)
    {
        if(runChart.clip!=null) return;
        while(nextAudio<noteCount && t>noteTime[nextAudio]-1.0)
        {
            AudioSource s=pool[poolIdx];
            poolIdx=(poolIdx+1)%pool.Length;
            s.clip=clips[noteMidi[nextAudio]];
            s.PlayScheduled(zeroDsp+noteTime[nextAudio]+audioOffset);
            if(nextAudio<2) Debug.Log("[Rhythm] 오디오 예약 note="+nextAudio+" dspNow="+F(AudioSettings.dspTime)+" at="+F(zeroDsp+noteTime[nextAudio]+audioOffset));
            nextAudio++;
        }
    }

    // ---- 노트 표시(보이는 노트만 풀에서 꺼내 씀) ----

    private int AcquireSlot(int note)
    {
        for(int s=0;s<PoolSize;s++)
        {
            if(slotOwner[s]<0)
            {
                slotOwner[s]=note;
                noteSlot[note]=s;
                slotObj[s].transform.rotation=Quaternion.LookRotation(lineFwd);
                slotObj[s].SetActive(true);
                slotCol[s]=Color.clear;
                return s;
            }
        }
        if(!poolWarned)
        {
            poolWarned=true;
            Debug.LogWarning("[Rhythm] 동시에 보이는 노트가 "+PoolSize+"개를 넘음");
        }
        return -1;
    }

    private void ReleaseSlot(int note)
    {
        int s=noteSlot[note];
        if(s<0) return;
        slotObj[s].SetActive(false);
        slotOwner[s]=-1;
        noteSlot[note]=-1;
    }

    private void UpdateNotes(double t)
    {
        while(visStart<noteCount && noteTime[visStart]-t<-0.3)
        {
            ReleaseSlot(visStart);
            visStart++;
        }
        for(int i=visStart;i<noteCount;i++)
        {
            double r=noteTime[i]-t;
            if(r>fallTime) break;
            if(result[i]==1)
            {
                ReleaseSlot(i);
                continue;
            }
            int s=noteSlot[i];
            if(s<0) s=AcquireSlot(i);
            if(s<0) continue;
            slotObj[s].transform.position=lineCenter+lineRight*LaneX(noteLane[i])+Vector3.up*(fallHeight*(float)(r/fallTime));
            Color c=result[i]==2?Color.red:HandColor(noteLane[i]<2?0:1);
            if(slotCol[s]!=c)
            {
                slotRend[s].material.color=c;
                slotCol[s]=c;
            }
        }
    }

    // ---- input ----

    private void UpdateHands()
    {
        Transform head=GetHead();
        float dt=Time.unscaledDeltaTime;
        for(int k=0;k<2;k++)
        {
            Hand h=hands[k];
            Vector3 p=OVRInput.GetLocalControllerPosition(h.ctrl);
            Vector3 lv=(h.hasPrev && dt>0f)?(p-h.prevPos)/dt:Vector3.zero;
            h.linSpeed=lv.magnitude;
            h.prevPos=p;
            h.hasPrev=true;
            Vector3 av=OVRInput.GetLocalControllerAngularVelocity(h.ctrl);
            h.angSpeed=av.magnitude;
            Vector3 v=mode==InputMode.Wrist?av:lv;
            h.velDir=v.sqrMagnitude>1e-6f?v.normalized:Vector3.zero;
            if(head!=null)
            {
                Quaternion inv=Quaternion.Inverse(Quaternion.Euler(0f,(state==State.Running && layoutLocked)?lockedYaw:head.localEulerAngles.y,0f));
                h.rel=inv*(p-head.localPosition);
                h.dy=h.rel.y-h.cy;
                Vector3 ar=inv*av;
                h.axisFrac=h.angSpeed>1e-3f?Mathf.Abs(ar.x)/h.angSpeed:0f;
            }
            h.u=(h.rel.x-h.cx)/Mathf.Max(0.01f,laneScale*h.halfW);
        }
    }

    // 손 위치 u로 레인 결정. 왼손: 왼쪽 = 레인0(바깥), 오른쪽 = 레인1(안쪽). 오른손: 왼쪽 = 레인2(안쪽), 오른쪽 = 레인3(바깥). 중심 근처면 -1
    private int LaneFromU(int hand,float u)
    {
        if(Mathf.Abs(u)<laneDeadZone) return -1;
        if(hand==0) return u>0f?1:0;
        return u>0f?3:2;
    }

    // 타격 순간 직전(0.05초)부터 확정 시점까지 중 중심에서 가장 멀리 간 좌우 위치(부호 포함)
    private float ExtremeU(Hand h,double from)
    {
        float best=h.u;
        float bestAbs=Mathf.Abs(best);
        int n=Mathf.Min(h.hn,24);
        for(int j=1;j<=n;j++)
        {
            int idx=(h.hn-j)%24;
            if(h.th[idx]<from) break;
            float a=Mathf.Abs(h.uh[idx]);
            if(a>bestAbs)
            {
                bestAbs=a;
                best=h.uh[idx];
            }
        }
        return best;
    }

    // Button: 검지 트리거 = 바깥 레인, 중지 그립 = 안쪽 레인
    private void PollButtons(double t)
    {
        if(t<0) return; // 카운트다운 중 입력은 무시
        if(OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger,OVRInput.Controller.LTouch)) Judge(t,0,0);
        if(OVRInput.GetDown(OVRInput.Button.PrimaryHandTrigger,OVRInput.Controller.LTouch)) Judge(t,1,0);
        if(OVRInput.GetDown(OVRInput.Button.PrimaryHandTrigger,OVRInput.Controller.RTouch)) Judge(t,2,1);
        if(OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger,OVRInput.Controller.RTouch)) Judge(t,3,1);
    }

    // Wrist/Arm의 "타격 순간" = 속도(Wrist: 각속도, Arm: 이동속도)가 최대인 순간. 레인 = 그 순간의 손 좌우 위치.
    // 반환값 true = 타격 확정, hitReal = 타격 순간(실시간 시계), lane = 결정된 레인(-1 = 불명)
    private bool PollHand(Hand h,double now,out double hitReal,out int lane)
    {
        hitReal=now;
        lane=-1;
        h.uh[h.hn%24]=h.u;
        h.th[h.hn%24]=now;
        h.hn++;
        float s=mode==InputMode.Wrist?h.angSpeed:h.linSpeed;
        if(mode==InputMode.Wrist && wristAxisRatio>0f && h.axisFrac<wristAxisRatio) s=0f;
        float thr=mode==InputMode.Wrist?angularThreshold:armSpeedThreshold;
        if(h.swState==0)
        {
            bool dirOk=!(mode==InputMode.Arm && armDownOnly) || (s>0f && -h.velDir.y>=downFrac); // Arm: 아래로 가는 동작만 시작으로 인정, 올리는 동작은 상태를 소비하지 않음
            if(s>thr && dirOk && now-h.lastHitReal>=cooldown)
            {
                h.swState=1;
                h.peakVal=s;
                h.peakTime=now;
                h.peakDir=h.velDir;
                h.peakU=h.u;
            }
        }
        else if(h.swState==1)
        {
            if(s>h.peakVal)
            {
                h.peakVal=s;
                h.peakTime=now;
                h.peakDir=h.velDir;
                h.peakU=h.u;
            }
            else if(s<h.peakVal*peakDrop || now-h.peakTime>=swingTimeout)
            {
                h.swState=2;
                bool ok=true;
                if(mode==InputMode.Arm && armDownOnly) ok=-h.peakDir.y>=downFrac; // 컨트롤러가 아래로 움직인 스트로크만
                else if(mode==InputMode.Wrist) ok=!(now-h.lastAcceptReal<returnWindow && Vector3.Dot(h.peakDir,h.lastDir)<returnDot); // 직전 타격의 되돌림 제외
                if(ok)
                {
                    h.lastHitReal=h.peakTime;
                    h.lastAcceptReal=h.peakTime;
                    h.lastDir=h.peakDir;
                    hitReal=h.peakTime;
                    // 사선으로 휘두를 때 최대 속도 순간이 아니라 도착한 쪽을 레인으로 봄: 확정 순간의 위치가 분명하면 그쪽, 중앙 근처면 최대 속도 전후의 가장 치우친 위치
                    if(Mathf.Abs(h.u)>=laneEndZone) lane=h.id==0?(h.u>0f?1:0):(h.u>0f?3:2);
                    else lane=LaneFromU(h.id,ExtremeU(h,h.peakTime-0.05));
                    return true;
                }
            }
        }
        else if(s<thr*rearmRatio || (now-h.peakTime>=0.35 && s<thr) || (mode==InputMode.Arm && armDownOnly && s>0.5f && Vector3.Dot(h.velDir,h.peakDir)<-0.3f)) h.swState=0; // Arm: 반대(위) 방향으로 움직이면 재장전
        return false;
    }

    // ---- judge ----

    private void Judge(double t,int lane,int hand)
    {
        if(lane<0)
        {
            extras++;
            LogJudge(-1,t,"Dead",lane,hand);
            Debug.Log("[Rhythm] Dead(레인 불명) hand="+hand+" t="+F(t));
            Flash(Color.yellow);
            return;
        }
        int best=-1;
        double bestAbs=1e9;
        int near=-1;
        double nearAbs=1e9;
        for(int i=0;i<noteCount;i++)
        {
            if(result[i]!=0) continue;
            double e=Math.Abs(t-noteTime[i]);
            if(e>hitWindow) continue;
            if(noteLane[i]==lane)
            {
                if(e<bestAbs)
                {
                    best=i;
                    bestAbs=e;
                }
            }
            else if(e<nearAbs)
            {
                near=i;
                nearAbs=e;
            }
        }
        if(best>=0)
        {
            result[best]=1;
            hits++;
            LogJudge(best,t,"Hit",lane,hand);
            if(hitSound && hitSource!=null) hitSource.PlayOneShot(hitClip,hitSoundVolume);
            Debug.Log("[Rhythm] Hit note="+best+" lane="+lane+" err="+F((t-noteTime[best])*1000.0)+"ms");
            Flash(Color.green);
        }
        else if(near>=0)
        {
            wrongLanes++;
            extras++;
            LogJudge(near,t,"WrongLane",lane,hand);
            Debug.Log("[Rhythm] WrongLane input="+lane+" note="+near+" noteLane="+noteLane[near]);
            Flash(Color.magenta);
        }
        else
        {
            extras++;
            LogJudge(-1,t,"Extra",lane,hand);
            Debug.Log("[Rhythm] Extra lane="+lane+" t="+F(t));
            Flash(Color.yellow);
        }
    }

    private void ExpireMisses(double t)
    {
        double margin=mode==InputMode.Button?0.0:expireMargin;
        for(int i=0;i<noteCount;i++)
        {
            if(result[i]==0 && t>noteTime[i]+hitWindow+margin)
            {
                result[i]=2;
                misses++;
                LogJudge(i,double.NaN,"Miss",-1,-1);
                Flash(Color.red);
            }
        }
    }

    private void Flash(Color c,float dur=0.15f)
    {
        flashColor=c;
        flashUntil=Time.unscaledTime+dur;
    }

    // ---- screen ----

    // 대기 중 선 색 = 현재 모드 (Button 회색, Wrist 주황, Arm 보라)
    private Color ModeColor()
    {
        if(mode==InputMode.Wrist) return new Color(1f,0.55f,0f);
        if(mode==InputMode.Arm) return new Color(0.6f,0.3f,0.9f);
        return Color.gray;
    }

    private void UpdateVisuals()
    {
        UpdateLineColor();
        UpdateCursors();
        UpdateGuides();
        UpdateHud();
    }

    private void UpdateLineColor()
    {
        Color baseColor=ModeColor();
        if(state==State.Running) baseColor=Color.white;
        else if(state==State.Calib) baseColor=Time.unscaledTimeAsDouble<calibZero?Color.magenta:new Color(0.2f,0.5f,1f);
        bool flashing=Time.unscaledTime<flashUntil;
        lineRend.material.color=flashing?flashColor:baseColor;
    }

    // 레인 안내선: 게임 중에는 길게, 대기 중에는 짧게(안내 글자와 겹치지 않게). 지금 손이 들어가 있는 레인은 밝게
    private void UpdateGuides()
    {
        bool show=state!=State.Calib && GetHead()!=null;
        float hgt=state==State.Running?fallHeight:0.18f;
        bool[] active=new bool[4];
        if(mode!=InputMode.Button)
        {
            for(int k=0;k<2;k++)
            {
                int l=LaneFromU(k,hands[k].u);
                if(l>=0) active[l]=true;
            }
        }
        for(int i=0;i<4;i++)
        {
            if(guides[i].activeSelf!=show) guides[i].SetActive(show);
            if(!show) continue;
            guides[i].transform.localScale=new Vector3(active[i]?0.014f:0.006f,hgt,0.006f);
            guides[i].transform.position=lineCenter+lineRight*LaneX(i)+Vector3.up*(hgt*0.5f);
            guides[i].transform.rotation=Quaternion.LookRotation(lineFwd);
            guides[i].GetComponent<Renderer>().material.color=active[i]?HandColor(i<2?0:1):new Color(0.3f,0.3f,0.3f);
        }
    }

    // Wrist/Arm에서만: 각 손의 좌우+높이 위치를 판정선 면에 표시(레인 안쪽 영역에 들어가면 밝아짐)
    private void UpdateCursors()
    {
        bool show=mode!=InputMode.Button && state!=State.Calib && GetHead()!=null;
        for(int k=0;k<2;k++)
        {
            if(cursors[k].activeSelf!=show) cursors[k].SetActive(show);
            if(!show)
            {
                trailN[k]=0;
                for(int j=0;j<TrailMax;j++)
                {
                    if(trailObj[k][j].activeSelf) trailObj[k][j].SetActive(false);
                }
                if(trailLine[k].enabled) trailLine[k].enabled=false;
                continue;
            }
            float mid=(k==0?-1f:1f)*laneGap;
            float dx=hands[k].u*laneScale*hands[k].halfW;
            float x=mid+Mathf.Clamp(dx*cursorGain,-laneGap*0.75f,laneGap*0.75f);
            float yy=Mathf.Clamp(hands[k].dy*cursorGain,-0.35f,0.5f); // 손 높이도 따라가서 사선 스윙이 사선으로 보임
            Vector3 pos=lineCenter+lineRight*x+Vector3.up*yy-lineFwd*0.03f;
            cursors[k].transform.position=pos;
            cursors[k].transform.rotation=Quaternion.LookRotation(lineFwd);
            Color c=Mathf.Abs(hands[k].u)<laneDeadZone?Color.gray:HandColor(k);
            cursorRend[k].material.color=c;
            // 지나온 자리(트레일): 최근 위치를 기록해 뒤로 갈수록 작고 어둡게
            trailHist[k][trailN[k]%HistLen]=pos;
            trailN[k]++;
            int dots=Mathf.Clamp(trailDots,0,TrailMax);
            bool useDots=trailStyle==TrailStyle.Dots || trailStyle==TrailStyle.Both;
            bool useLine=(trailStyle==TrailStyle.Line || trailStyle==TrailStyle.Both) && dots>0;
            if(trailLine[k].enabled!=useLine) trailLine[k].enabled=useLine;
            if(useLine)
            {
                int cnt=Mathf.Min(trailN[k],dots*TrailStep+1);
                trailLine[k].positionCount=cnt;
                for(int q=0;q<cnt;q++) trailLine[k].SetPosition(q,trailHist[k][(trailN[k]-1-q)%HistLen]);
            }
            for(int j=0;j<TrailMax;j++)
            {
                bool on=useDots && j<dots;
                if(trailObj[k][j].activeSelf!=on) trailObj[k][j].SetActive(on);
                if(!on) continue;
                int idx=Mathf.Max(0,trailN[k]-1-TrailStep*(j+1));
                float f=(j+1f)/(dots+1f);
                trailObj[k][j].transform.position=trailHist[k][idx%HistLen];
                trailObj[k][j].transform.rotation=Quaternion.LookRotation(lineFwd);
                float sz=Mathf.Lerp(0.045f,0.01f,f);
                trailObj[k][j].transform.localScale=new Vector3(sz,sz,sz);
                trailRend[k][j].material.color=Color.Lerp(c,new Color(0.1f,0.1f,0.1f),f);
            }
        }
    }

    private static string F(double v)
    {
        return v.ToString("F4",CultureInfo.InvariantCulture);
    }

    // ---- record ----

    private void LogJudge(int idx,double input,string res,int inLane,int hand)
    {
        bool hasInput=!double.IsNaN(input);
        string nl=idx>=0?noteLane[idx].ToString():"";
        string nt=idx>=0?F(noteTime[idx]):"";
        string it=hasInput?F(input):"";
        string er=(idx>=0 && hasInput)?F((input-noteTime[idx])*1000.0):"";
        string il=inLane>=0?inLane.ToString():"";
        string hd=hand==0?"L":(hand==1?"R":"");
        judgeLog.Append(participantId).Append(',').Append(mode).Append(',').Append(runChart.name).Append(',').Append(idx).Append(',').Append(nl).Append(',').Append(nt).Append(',').Append(it).Append(',').Append(er).Append(',').Append(res).Append(',').Append(il).Append(',').Append(hd).Append('\n');
    }

    private void LogPosition(double t)
    {
        posLog.Append(F(t));
        for(int k=0;k<2;k++)
        {
            Hand h=hands[k];
            if(t>=0) relList[k].Add(h.rel);
            posLog.Append(',').Append(F(h.prevPos.x)).Append(',').Append(F(h.prevPos.y)).Append(',').Append(F(h.prevPos.z)).Append(',').Append(F(h.angSpeed)).Append(',').Append(F(h.linSpeed)).Append(',').Append(F(h.u));
        }
        posLog.Append('\n');
    }

    private void EndRun()
    {
        state=State.Finished;
        layoutLocked=false;
        for(int i=0;i<PoolSize;i++)
        {
            slotObj[i].SetActive(false);
            slotOwner[i]=-1;
        }
        songSource.Stop();
        Save();
        if(isTutorial) tutorialDone=true;
        Flash(Color.cyan,1f);
        Debug.Log("[Rhythm] 종료 phase="+(isTutorial?"tutorial":"main")+" hit="+hits+" miss="+misses+" extra="+extras+" wrongLane="+wrongLanes+" hitRate="+F(100.0*hits/noteCount)+"%");
    }

    private void Save()
    {
        try
        {
            string stamp=DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string baseName="P"+participantId.ToString("D2")+"_"+mode+"_"+runChart.name+"_"+stamp;
            string dir=Application.persistentDataPath;
            string meta="# participant="+participantId+" mode="+mode+" chart="+runChart.name+" title="+runChart.title+" bpm="+F(bpm)+" window="+F(hitWindow)+" threshold="+F(angularThreshold)+" armThreshold="+F(armSpeedThreshold)+" armDownOnly="+armDownOnly+" peakDrop="+F(peakDrop)+" cooldown="+F(cooldown)+" laneScale="+F(laneScale)+" laneDeadZone="+F(laneDeadZone)+" wristAxisRatio="+F(wristAxisRatio)+" laneGap="+F(laneGap)+" cursorGain="+F(cursorGain)+" distance="+F(distance)+" phase="+(isTutorial?"tutorial":"main")+RangeMeta()+"\n";
            File.WriteAllText(Path.Combine(dir,baseName+"_judge.csv"),meta+"participant,mode,chart,noteIndex,lane,noteTimeS,inputTimeS,errorMs,result,inputLane,hand\n"+judgeLog);
            File.WriteAllText(Path.Combine(dir,baseName+"_pos.csv"),meta+"timeS,Lx,Ly,Lz,Lang,Llin,Lu,Rx,Ry,Rz,Rang,Rlin,Ru\n"+posLog);
            Debug.Log("[Rhythm] 저장됨: "+Path.Combine(dir,baseName)+"_*.csv");
        }
        catch(Exception e)
        {
            Debug.LogError("[Rhythm] 저장 실패: "+e.Message);
        }
    }

    private void OnApplicationPause(bool paused)
    {
        if(paused && state==State.Running) EndRun();
        if(paused && state==State.Calib) state=State.Idle;
    }

    // ---- range ----

    private static string CK(string n,int hand,int id)
    {
        return "c"+(hand==0?"L":"R")+n+"_"+id;
    }

    // 저장된 범위를 손 정보로 불러옴(참가자가 바뀌었거나 새로 설정했을 때)
    private void EnsureCalib()
    {
        if(calibId==participantId) return;
        calibId=participantId;
        for(int k=0;k<2;k++)
        {
            Hand h=hands[k];
            h.hasCalib=PlayerPrefs.HasKey(CK("D",k,participantId));
            if(h.hasCalib)
            {
                h.sx=PlayerPrefs.GetFloat(CK("SX",k,participantId));
                h.sy=PlayerPrefs.GetFloat(CK("SY",k,participantId));
                h.sz=PlayerPrefs.GetFloat(CK("SZ",k,participantId));
                h.d=PlayerPrefs.GetFloat(CK("D",k,participantId));
                h.cx=PlayerPrefs.GetFloat(CK("CX",k,participantId));
                h.cy=PlayerPrefs.GetFloat(CK("CY",k,participantId));
                h.halfW=Mathf.Max(0.05f,h.sx*0.5f);
            }
            else
            {
                h.sx=0f;
                h.sy=0f;
                h.sz=0f;
                h.d=0f;
                h.cx=k==0?-0.2f:0.2f;
                h.cy=-0.25f;
                h.halfW=0.2f;
            }
        }
    }

    private static float Percentile(List<float> sorted,float q)
    {
        if(sorted.Count==0) return 0f;
        float idx=q*(sorted.Count-1);
        int lo=Mathf.FloorToInt(idx);
        int hi=Mathf.Min(lo+1,sorted.Count-1);
        return Mathf.Lerp(sorted[lo],sorted[hi],idx-lo);
    }

    // 5~95 퍼센타일 폭(m): 튀는 값을 빼고 실제로 쓴 범위를 잼
    private static float Span(List<float> v)
    {
        if(v.Count<2) return 0f;
        List<float> sorted=new List<float>(v);
        sorted.Sort();
        return Percentile(sorted,0.95f)-Percentile(sorted,0.05f);
    }

    // CSV 맨 위 메모: 이 참가자의 설정 범위와 이번 판에서 실제로 쓴 이동 범위(cm). 설정 범위와 이동 범위 모두 머리 기준 좌표
    private string RangeMeta()
    {
        EnsureCalib();
        string m="";
        for(int k=0;k<2;k++)
        {
            Hand h=hands[k];
            string p=k==0?"L":"R";
            if(h.hasCalib) m+=" calib"+p+"X="+F(h.sx*100f)+" calib"+p+"Y="+F(h.sy*100f)+" calib"+p+"Z="+F(h.sz*100f)+" calib"+p+"D="+F(h.d*100f)+" calib"+p+"CX="+F(h.cx*100f);
            else m+=" calib"+p+"=none";
            List<float> xs=new List<float>();
            List<float> ys=new List<float>();
            List<float> zs=new List<float>();
            for(int i=0;i<relList[k].Count;i++)
            {
                xs.Add(relList[k][i].x);
                ys.Add(relList[k][i].y);
                zs.Add(relList[k][i].z);
            }
            m+=hands[k].homeSet?(" home"+p+"CX="+F(hands[k].homeCx*100f)):(" home"+p+"=none");
            m+=" run"+p+"X="+F(Span(xs)*100f)+" run"+p+"Y="+F(Span(ys)*100f)+" run"+p+"Z="+F(Span(zs)*100f);
        }
        return m;
    }

    private void StartCalib()
    {
        if(GetHead()==null)
        {
            Debug.LogError("[Rhythm] 카메라(OVRCameraRig)를 찾지 못함");
            return;
        }
        calibSamples[0]=new List<Vector3>();
        calibSamples[1]=new List<Vector3>();
        calibLog=new StringBuilder();
        calibZero=Time.unscaledTimeAsDouble+calibCountdown;
        state=State.Calib;
        Debug.Log("[Rhythm] 범위 설정 시작 participant="+participantId);
    }

    private void UpdateCalib()
    {
        double t=Time.unscaledTimeAsDouble-calibZero;
        if(t>=0 && t<calibTime && GetHead()!=null)
        {
            // 머리 위치/좌우 방향 기준 좌표(몸이 조금 움직여도 범위가 흔들리지 않게). 양손 동시에 기록
            Vector3 l=hands[0].rel;
            Vector3 r=hands[1].rel;
            calibSamples[0].Add(l);
            calibSamples[1].Add(r);
            calibLog.Append(F(t)).Append(',').Append(F(l.x)).Append(',').Append(F(l.y)).Append(',').Append(F(l.z)).Append(',').Append(F(r.x)).Append(',').Append(F(r.y)).Append(',').Append(F(r.z)).Append('\n');
        }
        else if(t>=calibTime) FinishCalib();
        PlaceLayout();
    }

    private bool CalcCalib(List<Vector3> smp,out float sx,out float sy,out float sz,out float d,out float cx,out float cy)
    {
        sx=0f;
        sy=0f;
        sz=0f;
        d=0f;
        cx=0f;
        cy=0f;
        int n=smp.Count;
        if(n<60) return false;
        List<float> xs=new List<float>(n);
        List<float> ys=new List<float>(n);
        List<float> zs=new List<float>(n);
        for(int i=0;i<n;i++)
        {
            xs.Add(smp[i].x);
            ys.Add(smp[i].y);
            zs.Add(smp[i].z);
            cx+=smp[i].x;
            cy+=smp[i].y;
        }
        cx/=n;
        cy/=n;
        List<float> rs=new List<float>(n);
        for(int i=0;i<n;i++) rs.Add(Mathf.Sqrt((xs[i]-cx)*(xs[i]-cx)+(ys[i]-cy)*(ys[i]-cy)));
        rs.Sort();
        sx=Span(xs);
        sy=Span(ys);
        sz=Span(zs);
        d=2f*Percentile(rs,0.95f); // 원을 그린 면(좌우-위아래)의 지름
        return true;
    }

    private void FinishCalib()
    {
        state=State.Idle;
        float[] sx=new float[2];
        float[] sy=new float[2];
        float[] sz=new float[2];
        float[] d=new float[2];
        float[] cx=new float[2];
        float[] cy=new float[2];
        for(int k=0;k<2;k++)
        {
            if(!CalcCalib(calibSamples[k],out sx[k],out sy[k],out sz[k],out d[k],out cx[k],out cy[k]) || d[k]<0.08f)
            {
                Debug.LogError("[Rhythm] 범위 설정 실패: hand="+(k==0?"L":"R")+" n="+calibSamples[k].Count+" D="+F(d[k]*100f)+"cm (양손 모두 원을 그려야 함)");
                Flash(Color.red,1f);
                return;
            }
        }
        for(int k=0;k<2;k++)
        {
            PlayerPrefs.SetFloat(CK("SX",k,participantId),sx[k]);
            PlayerPrefs.SetFloat(CK("SY",k,participantId),sy[k]);
            PlayerPrefs.SetFloat(CK("SZ",k,participantId),sz[k]);
            PlayerPrefs.SetFloat(CK("D",k,participantId),d[k]);
            PlayerPrefs.SetFloat(CK("CX",k,participantId),cx[k]);
            PlayerPrefs.SetFloat(CK("CY",k,participantId),cy[k]);
        }
        PlayerPrefs.Save();
        calibId=-1;
        EnsureCalib();
        tutorialDone=false;
        try
        {
            string stamp=DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string meta="# participant="+participantId+" calibLX="+F(sx[0]*100f)+" calibLY="+F(sy[0]*100f)+" calibLZ="+F(sz[0]*100f)+" calibLD="+F(d[0]*100f)+" calibLCX="+F(cx[0]*100f)+" calibRX="+F(sx[1]*100f)+" calibRY="+F(sy[1]*100f)+" calibRZ="+F(sz[1]*100f)+" calibRD="+F(d[1]*100f)+" calibRCX="+F(cx[1]*100f)+" (cm, 머리 기준 좌표)\n";
            File.WriteAllText(Path.Combine(Application.persistentDataPath,"P"+participantId.ToString("D2")+"_calib_"+stamp+".csv"),meta+"timeS,Lx,Ly,Lz,Rx,Ry,Rz\n"+calibLog);
        }
        catch(Exception e)
        {
            Debug.LogError("[Rhythm] 범위 저장 실패: "+e.Message);
        }
        Flash(Color.green,1f);
        Debug.Log("[Rhythm] 범위 설정 완료 participant="+participantId+" L: X="+F(sx[0]*100f)+" D="+F(d[0]*100f)+"cm  R: X="+F(sx[1]*100f)+" D="+F(d[1]*100f)+"cm");
    }

    // ---- UI ----

    private void BuildHud()
    {
        try
        {
            GameObject g=new GameObject("HUD");
            hud=g.AddComponent<TextMesh>();
            MeshRenderer mr=g.GetComponent<MeshRenderer>();
            if(mr==null) mr=g.AddComponent<MeshRenderer>();
            Font f=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if(f!=null)
            {
                hud.font=f;
                mr.sharedMaterial=f.material;
            }
            hud.anchor=TextAnchor.LowerCenter;
            hud.alignment=TextAlignment.Center;
            hud.fontSize=64;
            hud.characterSize=hudSize;
            hud.color=Color.white;
            hud.richText=true;
            hud.text="";
            hudRend=mr;
            // 글자 뒤 어두운 판(배경이 밝아도 잘 보이게)
            hudPanel=MakeCube(Vector3.one);
            hudPanel.name="HUDPanel";
            hudPanel.transform.SetParent(g.transform,false);
            hudPanel.GetComponent<Renderer>().material.color=new Color(0.04f,0.05f,0.08f);
            hudPanel.SetActive(false);
            // 정확도 전용 글자(흰 판 위의 검정 글씨)
            GameObject a=new GameObject("HUDAcc");
            a.transform.SetParent(g.transform,false);
            accText=a.AddComponent<TextMesh>();
            accRend=a.GetComponent<MeshRenderer>();
            if(accRend==null) accRend=a.AddComponent<MeshRenderer>();
            if(f!=null)
            {
                accText.font=f;
                accRend.sharedMaterial=f.material;
            }
            accText.anchor=TextAnchor.LowerCenter;
            accText.alignment=TextAlignment.Center;
            accText.fontSize=64;
            accText.characterSize=hudSize*1.3f;
            accText.color=Color.black;
            accText.richText=false;
            accText.text="";
            accPanel=MakeCube(Vector3.one);
            accPanel.name="HUDAccPanel";
            accPanel.transform.SetParent(a.transform,false);
            accPanel.GetComponent<Renderer>().material.color=Color.white;
            accPanel.SetActive(false);
        }
        catch(Exception e)
        {
            Debug.LogWarning("[Rhythm] 안내 글자 생성 실패: "+e.Message);
            hud=null;
        }
    }

    private void UpdateHud()
    {
        if(hud==null) return;
        string s="";
        string accStr="";
        if(state==State.Calib)
        {
            double t=Time.unscaledTimeAsDouble-calibZero;
            if(t<0) s="RANGE SETUP\nElbows fixed. Both hands. Get ready... "+Mathf.CeilToInt((float)(-t));
            else s="Draw circles with BOTH controllers\n"+Mathf.CeilToInt((float)(calibTime-t))+" s";
        }
        else if(state==State.Running)
        {
            if(runT<0) s="Get ready\nHold both hands at rest  "+Mathf.CeilToInt((float)(-runT));
        }
        else
        {
            EnsureCalib();
            bool has=hands[0].hasCalib && hands[1].hasCalib;
            string r=has?("range L "+(hands[0].d*100f).ToString("F0",CultureInfo.InvariantCulture)+"  R "+(hands[1].d*100f).ToString("F0",CultureInfo.InvariantCulture)+" cm"):"range NOT set";
            string next=(useTutorial && !tutorialDone)?"A = tutorial":"A = start";
            if(requireCalib && !has) next="A = range setup";
            string res="";
            if(state==State.Finished)
            {
                res="RESULT"+(isTutorial?" (tutorial)":"")+"\n<color=#7CFC00>Hit "+hits+"</color>   <color=#FF3030>Miss "+misses+"</color>   <color=#FFE600>Extra "+extras+"</color>\n\n";
                accStr="Accuracy "+Mathf.RoundToInt(100f*hits/Mathf.Max(1,noteCount))+"%";
            }
            s=res+"P"+participantId.ToString("D2")+"  "+mode+"\n"+charts[diff].name+": "+charts[diff].title+"  (stick up = song)\n<color="+(has?"#7CFC00":"#FF5050")+">"+r+"</color>  (stick down = set range)\ntrail: "+trailStyle+" (L stick click)\n<color=#66E0FF>"+next+"</color>";
        }
        if(s!=hudLast)
        {
            hudLast=s;
            hud.text=s;
            hud.characterSize=hudSize;
        }
        if(s.Length>0)
        {
            hud.transform.position=line.transform.position+Vector3.up*0.2f;
            hud.transform.rotation=line.transform.rotation;
        }
        FitPanel(hudRend,hudPanel,s.Length>0,0.012f);
        if(accText!=null)
        {
            accText.text=accStr;
            accText.characterSize=hudSize*1.3f;
            float top=hudRend!=null?hudRend.localBounds.max.y+0.012f:0f;
            accText.transform.localPosition=new Vector3(0f,top+0.03f,0f);
            FitPanel(accRend,accPanel,s.Length>0 && accStr.Length>0,0.012f);
        }
    }

    private void FitPanel(MeshRenderer mr,GameObject panel,bool show,float pad)
    {
        if(mr==null || panel==null) return;
        panel.SetActive(show);
        if(!show) return;
        Bounds b=mr.localBounds;
        panel.transform.localPosition=new Vector3(b.center.x,b.center.y,0.01f);
        panel.transform.localScale=new Vector3(b.size.x+pad*2f,b.size.y+pad*2f,0.004f);
    }
}

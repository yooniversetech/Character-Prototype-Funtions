using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 2단계 Trail 방식의 몸통 배치.
/// 머리가 지나간 경로(위치 + 면의 법선)를 이동 거리 기준으로 기록하고,
/// 각 몸통 뼈를 "머리로부터 원래 뼈 길이만큼 떨어진 경로 위 지점" 에 놓는다.
/// → 바닥에서 벽으로 꺾일 때 몸도 머리가 지나간 모서리를 그대로 따라 꺾인다.
/// S자 웨이브는 경로 기준 옆 방향(면 위) 오프셋으로 넣어서 벽/천장에서도 유지된다.
///
/// CharacterDefaultMove 의 Mode 가 Trail 일 때만 동작한다. (SurfaceAlign 일 때는 SnakeBodyWave 가 담당)
/// </summary>
[DefaultExecutionOrder(100)] // 이동 처리 이후에 뼈를 배치
public class SnakeTrailBody : MonoBehaviour
{
    private struct TrailPoint
    {
        public Vector3 position;
        public Vector3 up;
        public TrailPoint(Vector3 position, Vector3 up) { this.position = position; this.up = up; }
    }

    [Header("Reference")]
    [SerializeField] private CharacterDefaultMove characterMove;
    [Tooltip("몸통 뼈. 비워두면 이름이 boneNamePrefix 로 시작하는 뼈를 자동 수집")]
    [SerializeField] private Transform[] bones;
    [SerializeField] private string boneNamePrefix = "Body_Bones_";
    [Tooltip("머리가 뼈 체인의 끝(가장 깊은 자식) 쪽이면 체크. 첫 번째 뼈가 엉덩이라면 체크")]
    [SerializeField] private bool headIsChainEnd = true;

    [Header("Trail")]
    [Tooltip("경로를 기록하는 간격 (m). 작을수록 모서리를 정확히 따라가지만 점이 많아짐")]
    [SerializeField] private float recordSpacing = 0.01f;

    [Header("Wave (경로 기준 옆 방향 오프셋)")]
    [Tooltip("최대 속도일 때 옆으로 흔들리는 최대 거리 (m)")]
    [SerializeField] private float waveAmplitude = 0.03f;
    [Tooltip("최대 속도일 때 초당 웨이브 주기 수")]
    [SerializeField] private float frequency = 1.5f;
    [Tooltip("몸 전체에 들어가는 S자 개수")]
    [SerializeField] private float wavesAlongBody = 1.2f;
    [Tooltip("머리(0) → 꼬리(1) 위치별 흔들림 배율. 머리 쪽 0 = 머리는 경로 위에 고정")]
    [SerializeField] private AnimationCurve amplitudeAlongBody = new AnimationCurve(
        new Keyframe(0f, 0f), new Keyframe(0.25f, 0.5f), new Keyframe(1f, 1f));
    [SerializeField] private float blendSpeed = 4f;
    [SerializeField] private float minSpeed = 0.05f;

    [Header("Debug")]
    [SerializeField] private bool drawTrailGizmo = true;
    [Tooltip("마디 상태를 색으로 표시 (Scene 뷰 / Game 뷰 Gizmos 켜기). 초록=정상, 노랑=주의, 빨강=비정상\n" +
             "비정상 마디가 생기면 Console 에 어떤 마디가 왜 그런지 출력")]
    [SerializeField] private bool debugJoints = false;
    [Tooltip("원래 길이 대비 이 비율 이상 늘어나거나 줄어들면 경고")]
    [SerializeField] private float debugStretchLimit = 0.15f;
    [Tooltip("이웃 마디와 이 각도 이상 꺾이면 경고 (도)")]
    [SerializeField] private float debugBendLimit = 25f;

    private float lastDebugLogTime = float.NegativeInfinity;

    // 머리(0) → 꼬리 순서
    private Transform[] chain;
    private Vector3[] restLocalPositions;   // 복구용 (각 뼈의 localPosition)
    private Quaternion[] restLocalRotations;
    private Vector3[] restRootPositions;    // 캐릭터 루트 기준 위치 (원래 자세)
    private Quaternion[] restRootRotations; // 캐릭터 루트 기준 회전 (원래 자세)
    private Quaternion[] rotationOffsets;   // "경로 방향 프레임" → 뼈 회전 보정값
    private float[] distanceFromHead;
    private float bodyLength;

    // 몸통 체인의 부모 뼈 (이 모델에선 Root_Bone). 꼬리 쪽 정점 일부가 이 뼈에도 가중치를 갖고 있어서
    // 경로를 따라 같이 옮겨주지 않으면 꼬리 끝이 캐릭터 루트 쪽으로 끌려가 늘어나고/얇아진다.
    private Transform chainParent;
    private int chainParentAnchor;              // chainParent 가 붙어 있는 체인 인덱스 (머리 기준)
    private Vector3 parentRelPosition;          // 앵커 뼈 기준 상대 위치 (원래 자세)
    private Quaternion parentRelRotation;
    private Vector3 parentRestLocalPosition;    // 복구용
    private Quaternion parentRestLocalRotation;

    private readonly List<TrailPoint> trail = new List<TrailPoint>(256);
    private Vector3[] samplePositions;
    private Vector3[] pathPositions;   // 웨이브 오프셋 적용 전 경로 위 위치 (접선 계산용)
    private Vector3[] sampleUps;
    private Quaternion[] targetRotations;
    private bool active;
    private float phase;

    /// <summary>Trail 모드로 몸통을 배치 중인지</summary>
    public bool IsActive => active;

    /// <summary>
    /// 몸 전체가 걸쳐 있는 면들의 평균 위쪽 방향.
    /// 몸이 한 면 위에만 있으면 그 면의 법선, 바닥과 벽에 반씩 걸쳐 있으면 두 법선의 중간(45°)이 된다.
    /// 카메라 기준 축으로 사용 (머리만 벽에 붙은 순간 카메라가 확 돌아가지 않도록).
    /// </summary>
    public Vector3 BodyUp { get; private set; } = Vector3.up;
    private float currentWeight;

    private void Awake()
    {
        if (characterMove == null)
            characterMove = GetComponentInParent<CharacterDefaultMove>();

        if (bones == null || bones.Length == 0)
        {
            var list = new List<Transform>();
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith(boneNamePrefix)) list.Add(t);
            bones = list.ToArray();
        }

        if (bones.Length < 2)
        {
            Debug.LogWarning($"[{nameof(SnakeTrailBody)}] 몸통 뼈를 2개 이상 찾지 못했습니다 ('{boneNamePrefix}').", this);
            enabled = false;
            return;
        }

        // 계층 깊이 순(부모 → 자식)으로 정렬 후, 머리 → 꼬리 순서로 맞춤
        System.Array.Sort(bones, (a, b) => Depth(a).CompareTo(Depth(b)));
        chain = (Transform[])bones.Clone();
        if (headIsChainEnd) System.Array.Reverse(chain);

        int n = chain.Length;
        restLocalPositions = new Vector3[n];
        restLocalRotations = new Quaternion[n];
        restRootPositions = new Vector3[n];
        restRootRotations = new Quaternion[n];
        rotationOffsets = new Quaternion[n];
        distanceFromHead = new float[n];
        samplePositions = new Vector3[n];
        pathPositions = new Vector3[n];
        sampleUps = new Vector3[n];
        targetRotations = new Quaternion[n];

        // 체인 최상위 뼈(계층상 가장 얕은 뼈)의 부모가 캐릭터 루트가 아니면, 그 부모도 같이 옮길 대상
        Transform shallowest = bones[0];
        if (shallowest.parent != null && shallowest.parent != transform)
        {
            chainParent = shallowest.parent;
            chainParentAnchor = System.Array.IndexOf(chain, shallowest);
            Transform anchor = chain[chainParentAnchor];
            Quaternion invAnchor = Quaternion.Inverse(anchor.rotation);
            parentRelPosition = invAnchor * (chainParent.position - anchor.position);
            parentRelRotation = invAnchor * chainParent.rotation;
            parentRestLocalPosition = chainParent.localPosition;
            parentRestLocalRotation = chainParent.localRotation;
        }

        Quaternion invRoot = Quaternion.Inverse(transform.rotation);
        for (int k = 0; k < n; k++)
        {
            restLocalPositions[k] = chain[k].localPosition;
            restLocalRotations[k] = chain[k].localRotation;
            restRootPositions[k] = transform.InverseTransformPoint(chain[k].position);
            restRootRotations[k] = invRoot * chain[k].rotation;
        }

        for (int k = 0; k < n; k++)
        {
            if (k > 0) distanceFromHead[k] = distanceFromHead[k - 1] + Vector3.Distance(restRootPositions[k - 1], restRootPositions[k]);

            // 원래 자세에서 이 뼈가 "머리 쪽을 바라보는 방향" 프레임 (루트 기준, 위 = 루트 위)
            Vector3 dir = k == 0 ? Vector3.forward : (restRootPositions[k - 1] - restRootPositions[k]).normalized;
            rotationOffsets[k] = Quaternion.Inverse(SafeLook(dir, Vector3.up)) * restRootRotations[k];
        }
        bodyLength = distanceFromHead[n - 1];

        // 몸이 루트에서 멀리 떨어져도(벽에 걸쳐 있어도) 화면에서 사라지지 않도록
        foreach (var smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            smr.updateWhenOffscreen = true;
    }

    private static int Depth(Transform t)
    {
        int d = 0;
        for (Transform p = t.parent; p != null; p = p.parent) d++;
        return d;
    }

    private void LateUpdate()
    {
        bool shouldBeActive = characterMove != null && characterMove.Mode == CharacterDefaultMove.MovementMode.Trail;

        if (shouldBeActive && !active) InitTrail();
        if (!shouldBeActive && active) RestorePose();
        active = shouldBeActive;
        if (!active) return;

        Vector3 headPos = transform.TransformPoint(restRootPositions[0]);
        Vector3 headUp = transform.up;

        RecordTrail(headPos, headUp);
        UpdateWave();
        PlaceBones(headPos, headUp);
    }

    /// <summary>현재(원래) 자세의 뼈 위치로 경로를 미리 채운다 → 시작할 때 몸이 펴진 상태</summary>
    private void InitTrail()
    {
        trail.Clear();
        for (int k = chain.Length - 1; k >= 0; k--) // 꼬리(오래된 점) → 머리(최신 점)
            trail.Add(new TrailPoint(transform.TransformPoint(restRootPositions[k]), transform.up));
        currentWeight = 0f;
    }

    private void RecordTrail(Vector3 headPos, Vector3 headUp)
    {
        if (Vector3.Distance(trail[trail.Count - 1].position, headPos) >= recordSpacing)
            trail.Add(new TrailPoint(headPos, headUp));

        // 몸 길이 + 여유분보다 오래된 점은 삭제
        float keep = bodyLength + recordSpacing * 4f;
        float length = Vector3.Distance(headPos, trail[trail.Count - 1].position);
        for (int i = trail.Count - 1; i > 0; i--)
        {
            length += Vector3.Distance(trail[i].position, trail[i - 1].position);
            if (length > keep)
            {
                trail.RemoveRange(0, i - 1);
                break;
            }
        }
    }

    /// <summary>머리에서 경로를 따라 distance 만큼 뒤의 위치/위쪽 방향</summary>
    private void SampleTrail(Vector3 headPos, Vector3 headUp, float distance, out Vector3 position, out Vector3 up)
    {
        Vector3 prevPos = headPos;
        Vector3 prevUp = headUp;
        float acc = 0f;

        for (int i = trail.Count - 1; i >= 0; i--)
        {
            float seg = Vector3.Distance(prevPos, trail[i].position);
            if (seg > 1e-6f && acc + seg >= distance)
            {
                float t = (distance - acc) / seg;
                position = Vector3.Lerp(prevPos, trail[i].position, t);
                up = Vector3.Slerp(prevUp, trail[i].up, t);
                return;
            }
            acc += seg;
            prevPos = trail[i].position;
            prevUp = trail[i].up;
        }

        // 경로가 모자라면 마지막 방향으로 연장
        Vector3 dir = trail.Count >= 2 ? (trail[0].position - trail[1].position).normalized : -transform.forward;
        position = prevPos + dir * (distance - acc);
        up = prevUp;
    }

    private void UpdateWave()
    {
        float speed = characterMove.CurrentSpeed;
        float maxSpeed = Mathf.Max(characterMove.MoveSpeed, 0.0001f);
        float speedRatio = speed < minSpeed ? 0f : Mathf.Clamp01(speed / maxSpeed);

        currentWeight = Mathf.MoveTowards(currentWeight, speedRatio, blendSpeed * Time.deltaTime);
        phase = (phase + frequency * speedRatio * Mathf.PI * 2f * Time.deltaTime) % (Mathf.PI * 2f);
    }

    private void PlaceBones(Vector3 headPos, Vector3 headUp)
    {
        int n = chain.Length;

        // 1) 경로 위 위치 샘플링
        Vector3 upSum = Vector3.zero;
        for (int k = 0; k < n; k++)
        {
            SampleTrail(headPos, headUp, distanceFromHead[k], out samplePositions[k], out sampleUps[k]);
            upSum += sampleUps[k];
        }
        // 바닥 → 천장처럼 정반대 면에 걸쳐 평균이 0 에 가까우면 머리 기준으로
        BodyUp = upSum.sqrMagnitude > 0.01f ? upSum.normalized : headUp;

        // 2) S자 웨이브: 경로 접선과 면 법선에 수직인 옆 방향으로 오프셋
        //    접선은 반드시 "오프셋 전" 경로 위치로 계산해야 한다.
        //    (예전엔 samplePositions 를 앞에서부터 바로 덮어쓰면서 접선을 구해서, 앞 마디의 옆 오프셋이
        //     다음 마디의 접선을 비틀고 → 옆 방향이 앞뒤 방향으로 돌아가 → 마디가 경로를 따라 앞뒤로 밀려
        //     순서가 뒤집혔다. 오프셋이 클수록(꼬리 쪽) 심해짐)
        if (currentWeight > 0f && waveAmplitude > 0f)
        {
            System.Array.Copy(samplePositions, pathPositions, n);

            Vector3 prevTangent = transform.forward;
            for (int k = 1; k < n; k++)
            {
                // 앞뒤 이웃의 중앙 차분 → 경로 방향을 더 매끄럽게 추정 (마지막 마디는 앞쪽만 사용)
                Vector3 tangent = k < n - 1 ? pathPositions[k - 1] - pathPositions[k + 1]
                                            : pathPositions[k - 1] - pathPositions[k];
                tangent = tangent.sqrMagnitude > 1e-10f ? tangent.normalized : prevTangent;
                prevTangent = tangent;

                Vector3 side = Vector3.Cross(sampleUps[k], tangent).normalized;
                float t = distanceFromHead[k] / bodyLength;
                float offset = waveAmplitude * currentWeight * amplitudeAlongBody.Evaluate(t)
                             * Mathf.Sin(phase - t * wavesAlongBody * Mathf.PI * 2f);
                samplePositions[k] += side * offset;
            }
        }

        if (debugJoints) DebugJoints();

        // 3) 각 뼈의 목표 회전 계산
        for (int k = 0; k < n; k++)
        {
            if (k == 0)
            {
                targetRotations[k] = transform.rotation * restRootRotations[0]; // 머리는 캐릭터(머리 콜라이더) 방향 그대로
            }
            else
            {
                Vector3 dir = samplePositions[k - 1] - samplePositions[k];
                if (dir.sqrMagnitude < 1e-8f) dir = transform.forward;
                targetRotations[k] = SafeLook(dir.normalized, sampleUps[k]) * rotationOffsets[k];
            }
        }

        // 4) 체인의 부모 뼈(Root_Bone)를 원래 자세의 상대 위치 그대로 꼬리 뼈에 붙여서 같이 이동
        if (chainParent != null)
        {
            int a = chainParentAnchor;
            chainParent.SetPositionAndRotation(samplePositions[a] + targetRotations[a] * parentRelPosition,
                                               targetRotations[a] * parentRelRotation);
        }

        // 5) 부모 → 자식 순서로 월드 위치/회전 지정 (머리가 체인 끝이면 꼬리부터)
        for (int j = 0; j < n; j++)
        {
            int k = headIsChainEnd ? n - 1 - j : j;
            chain[k].SetPositionAndRotation(samplePositions[k], targetRotations[k]);
        }
    }

    /// <summary>
    /// 진단용: 각 마디(뼈 사이 구간)의 늘어남/줄어듦, 이웃 마디와의 꺾임, 방향 뒤집힘을 검사해서 색으로 그린다.
    /// 마디가 얇아 보이는 원인이 "늘어남" 인지 "급격한 꺾임" 인지 "뒤집힘(경로가 접힘)" 인지 구분하기 위함.
    /// </summary>
    private void DebugJoints()
    {
        int n = chain.Length;
        var sb = new System.Text.StringBuilder();
        Vector3 prevDir = Vector3.zero;

        for (int k = 1; k < n; k++)
        {
            Vector3 seg = samplePositions[k - 1] - samplePositions[k];
            float restLen = distanceFromHead[k] - distanceFromHead[k - 1];
            float stretch = restLen > 1e-6f ? seg.magnitude / restLen - 1f : 0f;
            Vector3 dir = seg.sqrMagnitude > 1e-10f ? seg.normalized : Vector3.zero;
            float bend = prevDir != Vector3.zero && dir != Vector3.zero ? Vector3.Angle(prevDir, dir) : 0f;
            prevDir = dir;

            bool flipped = bend > 90f;
            bool bad = flipped || Mathf.Abs(stretch) > debugStretchLimit * 2f || bend > debugBendLimit * 2f;
            bool warn = Mathf.Abs(stretch) > debugStretchLimit || bend > debugBendLimit;

            Color c = bad ? Color.red : warn ? Color.yellow : Color.green;
            Debug.DrawLine(samplePositions[k - 1], samplePositions[k], c);
            Debug.DrawRay(samplePositions[k], sampleUps[k] * 0.02f, c);

            if (bad)
                sb.Append($"\n  {chain[k].name}: 길이 {stretch * 100f:+0;-0}%, 꺾임 {bend:0}°{(flipped ? " (방향 뒤집힘 = 경로 접힘)" : "")}");
        }

        if (sb.Length > 0 && Time.unscaledTime - lastDebugLogTime > 0.5f)
        {
            lastDebugLogTime = Time.unscaledTime;
            Debug.LogWarning($"[{nameof(SnakeTrailBody)}] 비정상 마디 (frame {Time.frameCount}){sb}", this);
        }
    }

    private static Quaternion SafeLook(Vector3 forward, Vector3 up)
    {
        Vector3 u = Vector3.ProjectOnPlane(up, forward);
        if (u.sqrMagnitude < 1e-6f) u = Vector3.ProjectOnPlane(Vector3.up, forward);
        if (u.sqrMagnitude < 1e-6f) u = Vector3.ProjectOnPlane(Vector3.forward, forward);
        return Quaternion.LookRotation(forward, u.normalized);
    }

    /// <summary>Trail 모드를 벗어날 때 뼈를 원래 로컬 자세로 복구</summary>
    private void RestorePose()
    {
        if (chainParent != null)
        {
            chainParent.localPosition = parentRestLocalPosition;
            chainParent.localRotation = parentRestLocalRotation;
        }

        for (int k = 0; k < chain.Length; k++)
        {
            chain[k].localPosition = restLocalPositions[k];
            chain[k].localRotation = restLocalRotations[k];
        }
    }

    private void OnDisable()
    {
        if (active && chain != null) RestorePose();
        active = false;
    }

    private void OnDrawGizmosSelected()
    {
        if (!drawTrailGizmo || trail.Count < 2) return;
        Gizmos.color = Color.cyan;
        for (int i = 1; i < trail.Count; i++)
            Gizmos.DrawLine(trail[i - 1].position, trail[i].position);
        Gizmos.color = Color.yellow;
        for (int i = 0; i < trail.Count; i += 5)
            Gizmos.DrawRay(trail[i].position, trail[i].up * 0.03f);
    }
}

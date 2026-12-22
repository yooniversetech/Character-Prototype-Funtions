using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 뱀 몸통 뼈(Body_Bones_XX)에 사인파 굴곡을 적용해 S자로 기어가는 모습을 만든다.
/// 루트(콜라이더/KinematicMotor)는 건드리지 않고, 눈에 보이는 뼈만 휘게 한다.
///
/// 뼈 계층이 엉덩이 → 머리 순서(엉덩이가 부모)여도 머리를 고정점으로 삼는다.
///  1) 각 뼈의 "월드 기준 방향" 을 머리에서의 거리에 따른 사인값으로 정한다 (머리 쪽은 0 에 가깝게)
///  2) 그렇게 휘면 계층 루트(엉덩이)가 고정이라 머리가 옆으로 밀리므로,
///     머리 위치가 원래 자리로 돌아오도록 체인 전체를 평행이동시킨다
/// → 머리는 제자리/정면 유지, 꼬리(엉덩이) 쪽이 크게 흔들린다.
/// </summary>
[DefaultExecutionOrder(100)] // 이동/Animator 처리 이후에 뼈를 덮어쓰기 위함
public class SnakeBodyWave : MonoBehaviour
{
    [Header("Reference")]
    [SerializeField] private CharacterDefaultMove characterMove;
    [Tooltip("몸통 뼈. 비워두면 이름이 boneNamePrefix 로 시작하는 뼈를 자동 수집 (계층 순서로 정렬됨)")]
    [SerializeField] private Transform[] bones;
    [SerializeField] private string boneNamePrefix = "Body_Bones_";
    [Tooltip("머리가 뼈 체인의 끝(가장 깊은 자식) 쪽이면 체크. 첫 번째 뼈가 엉덩이라면 체크")]
    [SerializeField] private bool headIsChainEnd = true;

    [Header("Wave")]
    [Tooltip("최대 속도일 때 몸통이 진행 방향에서 틀어지는 최대 각도(도)")]
    [SerializeField] private float amplitude = 35f;
    [Tooltip("최대 속도일 때 초당 웨이브 주기 수")]
    [SerializeField] private float frequency = 1.5f;
    [Tooltip("몸 전체에 들어가는 S자 개수 (1 = S자 하나)")]
    [SerializeField] private float wavesAlongBody = 1.2f;
    [Tooltip("머리(0) → 꼬리(1) 위치별 굴곡 배율. 머리 쪽을 0 으로 두면 머리 방향이 고정된다")]
    [SerializeField] private AnimationCurve amplitudeAlongBody = new AnimationCurve(
        new Keyframe(0f, 0f), new Keyframe(0.25f, 0.5f), new Keyframe(1f, 1f));
    [Tooltip("걷기 시작/멈출 때 굴곡이 커지고 작아지는 속도")]
    [SerializeField] private float blendSpeed = 4f;
    [Tooltip("이 속도 미만이면 정지로 간주")]
    [SerializeField] private float minSpeed = 0.05f;

    [Header("Bend Axis")]
    [Tooltip("휘는 회전축 (캐릭터 로컬 기준). 보통 위쪽(0,1,0) = 좌우로 휨")]
    [SerializeField] private Vector3 bendAxis = Vector3.up;
    [Tooltip("머리 위치를 고정하기 위해 체인을 평행이동시킬지 여부")]
    [SerializeField] private bool pinHeadPosition = true;

    private Quaternion[] baseLocalRotations;
    private Vector3 baseRootLocalPosition;
    private Quaternion[] baseWorldRotations; // 매 프레임 재사용 버퍼
    private float phase;
    private float currentWeight; // 0 = 일자로 펴짐, 1 = 최대 굴곡

    private Transform ChainRoot => bones[0];
    private Transform HeadBone => headIsChainEnd ? bones[bones.Length - 1] : bones[0];

    private void Awake()
    {
        if (characterMove == null)
            characterMove = GetComponentInParent<CharacterDefaultMove>();

        if (bones == null || bones.Length == 0)
            bones = CollectBones();

        if (bones.Length == 0)
        {
            Debug.LogWarning($"[{nameof(SnakeBodyWave)}] '{boneNamePrefix}' 로 시작하는 뼈를 찾지 못했습니다.", this);
            return;
        }

        // 부모 → 자식 순서 보장 (월드 회전을 부모부터 덮어써야 하므로)
        System.Array.Sort(bones, (a, b) => Depth(a).CompareTo(Depth(b)));

        baseLocalRotations = new Quaternion[bones.Length];
        baseWorldRotations = new Quaternion[bones.Length];
        for (int i = 0; i < bones.Length; i++)
            baseLocalRotations[i] = bones[i].localRotation;
        baseRootLocalPosition = ChainRoot.localPosition;
    }

    private Transform[] CollectBones()
    {
        var list = new List<Transform>();
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
            if (t.name.StartsWith(boneNamePrefix))
                list.Add(t);
        return list.ToArray();
    }

    private static int Depth(Transform t)
    {
        int d = 0;
        for (Transform p = t.parent; p != null; p = p.parent) d++;
        return d;
    }

    private void LateUpdate()
    {
        if (bones == null || bones.Length == 0 || baseLocalRotations == null) return;

        // Trail 모드에서는 SnakeTrailBody 가 뼈를 배치하므로 건드리지 않는다
        if (characterMove != null && characterMove.Mode == CharacterDefaultMove.MovementMode.Trail) return;

        // 0 ~ 1 사이의 속도 비율
        float speed = characterMove != null ? characterMove.CurrentSpeed : 0f;
        float maxSpeed = characterMove != null ? Mathf.Max(characterMove.MoveSpeed, 0.0001f) : 1f;
        float speedRatio = speed < minSpeed ? 0f : Mathf.Clamp01(speed / maxSpeed);

        // 굴곡 크기는 부드럽게 따라가고, 위상은 속도에 비례해 진행 (멈추면 웨이브도 멈춤)
        currentWeight = Mathf.MoveTowards(currentWeight, speedRatio, blendSpeed * Time.deltaTime);
        phase += frequency * speedRatio * Mathf.PI * 2f * Time.deltaTime;
        phase %= Mathf.PI * 2f;

        // 1) 원래 자세로 리셋
        ChainRoot.localPosition = baseRootLocalPosition;
        for (int i = 0; i < bones.Length; i++)
            bones[i].localRotation = baseLocalRotations[i];

        if (currentWeight <= 0f) return;

        // 리셋된(일자) 자세에서의 월드 회전과 머리 위치 기록
        for (int i = 0; i < bones.Length; i++)
            baseWorldRotations[i] = bones[i].rotation;
        Vector3 headRestPosition = HeadBone.position;

        Vector3 axis = transform.TransformDirection(bendAxis).normalized;
        int last = Mathf.Max(bones.Length - 1, 1);
        float phaseStep = wavesAlongBody * Mathf.PI * 2f / last;

        // 2) 각 뼈의 월드 방향을 사인파로 지정 (부모 → 자식 순으로 덮어씀)
        for (int i = 0; i < bones.Length; i++)
        {
            // 머리에서의 거리 (0 = 머리, last = 꼬리)
            int fromHead = headIsChainEnd ? last - i : i;
            float t = fromHead / (float)last;

            // 머리 → 꼬리 방향으로 위상이 밀리며 웨이브가 뒤로 전파
            float angle = amplitude * currentWeight
                        * amplitudeAlongBody.Evaluate(t)
                        * Mathf.Sin(phase - fromHead * phaseStep);

            bones[i].rotation = Quaternion.AngleAxis(angle, axis) * baseWorldRotations[i];
        }

        // 3) 머리가 원래 자리에 오도록 체인 전체를 평행이동 → 머리 고정, 엉덩이 쪽이 흔들림
        if (pinHeadPosition)
        {
            Vector3 offset = headRestPosition - HeadBone.position;
            offset = Vector3.ProjectOnPlane(offset, axis); // 휘는 평면 안에서만 보정
            ChainRoot.position += offset;
        }
    }

    private void OnDisable()
    {
        // 비활성화 시 원래 자세로 복구
        if (bones == null || baseLocalRotations == null) return;
        if (bones.Length > 0 && bones[0] != null) bones[0].localPosition = baseRootLocalPosition;
        for (int i = 0; i < bones.Length && i < baseLocalRotations.Length; i++)
            if (bones[i] != null) bones[i].localRotation = baseLocalRotations[i];
    }
}

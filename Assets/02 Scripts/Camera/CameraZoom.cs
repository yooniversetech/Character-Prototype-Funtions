using UnityEngine;

/// <summary>
/// 휠 줌 + 카메라 충돌 처리 ("Collide and Slide" 방식).
///
/// 이전 방식(막히면 회전 중심 쪽으로 당기고, 풀리면 다시 밀어냄)은
/// 벽을 스치듯 지나갈 때 매 프레임 "막힘 ↔ 풀림" 이 반복되어 카메라가 덜덜 떨렸다.
///
/// 지금 방식은 캐릭터의 KinematicMotor 와 같은 원리다.
///  1) 회전 중심에서 원하는 카메라 위치까지 카메라 크기의 구를 이동시켜 본다 (SphereCast)
///  2) 벽에 닿으면 닿은 지점까지만 가고, 남은 이동량은 벽면을 따라 미끄러지게 한다
///  3) 그 결과(충돌 보정량)만 부드럽게 따라가게 해서 작은 떨림을 흡수한다
///     - 장애물이 없을 땐 보정량이 0 이라 마우스 회전은 지연 없이 즉시 반영
///     - 부드럽게 따라간 위치가 벽 너머라면 즉시 벽 앞으로 (뚫림 방지는 항상 우선)
///  4) 카메라는 항상 회전 중심(캐릭터)을 바라본다
/// </summary>
[DefaultExecutionOrder(200)] // CameraRigController(위치/회전) 이후에 실행해야 한 프레임 늦는 떨림이 없음
public class CameraZoom : MonoBehaviour
{
    [Header("Target")]
    [SerializeField] private Transform target;        // 카메라가 바라볼 캐릭터 (플레이어)
    [Tooltip("켜면 target 대신 부모(Camera Pivot) 위치를 회전 중심으로 사용. 리그가 캐릭터(머리)를 따라가므로 벽/천장에서도 정확")]
    [SerializeField] private bool orbitAroundParent = true;

    [Header("Setting")]
    [SerializeField] private float zoomSpeed = 2.0f;  // 스크롤 속도
    [SerializeField] private float currentDis = 5.0f; // 현제 캐릭터와 카메라의 거리
    [SerializeField] private float minDis = 2.0f;     // 카메라 줌 최소 거리
    [SerializeField] private float maxDis = 10.0f;    // 카메라 줌 최대 거리

    [Header("Collision")]
    [SerializeField] private bool useCollision = true;
    [Tooltip("카메라가 부딪힐 레이어")]
    [SerializeField] private LayerMask collisionMask = ~0;
    [Tooltip("카메라 충돌에서 제외할 레이어 이름 (작은 소품/아이템 등). Collision Mask 에서 자동으로 빠짐")]
    [SerializeField] private string[] ignoredLayerNames = { "Item", "UI", "Ignore Raycast" };
    [Tooltip("켜면 카메라 Near Clip Plane 의 모서리까지 덮도록 충돌 반지름을 자동 계산")]
    [SerializeField] private bool autoRadiusFromNearPlane = true;
    [Tooltip("카메라 크기로 취급할 구 반지름 (자동 계산을 끈 경우 사용)")]
    [SerializeField] private float collisionRadius = 0.15f;
    [Tooltip("벽 표면에서 띄울 여유 거리")]
    [SerializeField] private float skinWidth = 0.02f;
    [Tooltip("벽을 따라 미끄러지는 최대 반복 횟수 (모서리에서 2~3 면을 연속으로 처리)")]
    [SerializeField] private int maxSlideIterations = 3;
    [Tooltip("무시할 캐릭터 루트. 비워두면 'Player' 태그 오브젝트의 최상위 부모를 사용")]
    [SerializeField] private Transform ignoreRoot;

    [Header("Smoothing")]
    [Tooltip("충돌 보정이 따라오는 시간 (초). 클수록 부드럽지만 반응이 늦음")]
    [SerializeField] private float correctionSmoothTime = 0.12f;

    private readonly RaycastHit[] hits = new RaycastHit[16];
    private readonly Collider[] overlaps = new Collider[16];
    private Camera cam;

    private Vector3 smoothedCorrection;   // 원하는 위치 → 실제 위치 보정량 (부드럽게 따라감)
    private Vector3 correctionVelocity;

    private void Start()
    {
        cam = GetComponent<Camera>();

        if (ignoreRoot == null)
        {
            GameObject player = GameObject.FindGameObjectWithTag("Player");
            if (player != null) ignoreRoot = player.transform.root;
        }

        if (ignoredLayerNames != null && ignoredLayerNames.Length > 0)
            collisionMask &= ~LayerMask.GetMask(ignoredLayerNames);
    }

    /// <summary>
    /// 실제로 쓸 충돌 반지름.
    /// 카메라는 점이 아니라 Near Clip Plane 이라는 "사각형 창" 으로 세상을 보므로,
    /// 반지름이 카메라 위치 → Near Plane 모서리까지의 거리보다 커야 벽 너머가 비치지 않는다.
    /// </summary>
    private float CollisionRadius
    {
        get
        {
            if (!autoRadiusFromNearPlane || cam == null) return collisionRadius;
            float near = cam.nearClipPlane;
            float halfH = near * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float halfW = halfH * cam.aspect;
            return Mathf.Sqrt(near * near + halfH * halfH + halfW * halfW) * 1.1f;
        }
    }

    private void LateUpdate()
    {
        Transform center = (orbitAroundParent && transform.parent != null) ? transform.parent : target;
        if (!center) return;

        // ── 줌 ──
        float scrollInput = Input.GetAxis("Mouse ScrollWheel");
        if (scrollInput != 0) currentDis -= scrollInput * zoomSpeed;
        currentDis = Mathf.Clamp(currentDis, minDis, maxDis);

        // ── 기준 방향 (부모 Pivot 기준. 카메라 자신의 회전은 아래에서 바뀌므로 쓰면 안 됨) ──
        Transform pivot = transform.parent;
        Vector3 lookTarget = center.position;
        Vector3 back = pivot != null ? -pivot.forward : -transform.forward;
        Vector3 rigUp = (pivot != null && pivot.parent != null) ? pivot.parent.up : Vector3.up;

        float radius = CollisionRadius;
        Vector3 origin = useCollision ? GetSafeOrigin(lookTarget, rigUp, radius) : lookTarget;
        Vector3 desired = origin + back * currentDis;

        Vector3 finalPos = desired;
        if (useCollision)
        {
            // 1) 벽을 따라 미끄러진 목표 위치
            Vector3 resolved = CollideAndSlide(origin, desired, radius);

            // 2) 보정량만 부드럽게 따라감 (장애물이 없으면 0 → 마우스 회전은 즉시 반영)
            Vector3 targetCorrection = resolved - desired;
            smoothedCorrection = Vector3.SmoothDamp(smoothedCorrection, targetCorrection, ref correctionVelocity, correctionSmoothTime);
            Vector3 candidate = desired + smoothedCorrection;

            // 3) 부드럽게 따라간 위치가 벽 너머라면 즉시 벽 앞으로 (뚫림 방지 우선)
            finalPos = CollideAndSlide(origin, candidate, radius);
            if ((finalPos - candidate).sqrMagnitude > 1e-6f)
            {
                smoothedCorrection = finalPos - desired;
                correctionVelocity = Vector3.zero;
            }
        }

        transform.position = finalPos;

        // 4) 항상 캐릭터(회전 중심)를 바라봄
        Vector3 look = lookTarget - finalPos;
        if (look.sqrMagnitude > 1e-6f)
            transform.rotation = Quaternion.LookRotation(look, rigUp);
    }

    /// <summary>
    /// 충돌 검사를 시작할 위치.
    /// 캐릭터가 작아서 회전 중심(머리)이 바닥/벽에서 몇 cm 밖에 안 떨어져 있다 → 그 자리에서 카메라 크기의 구를 만들면
    /// 시작부터 면과 겹쳐서 SphereCast 가 그 면을 못 본다. 그래서 면 바깥(rigUp) 쪽으로 반지름만큼 띄워서 시작한다.
    /// </summary>
    private Vector3 GetSafeOrigin(Vector3 center, Vector3 up, float radius)
    {
        for (int i = 1; i <= 3; i++)
        {
            Vector3 candidate = center + up * (radius + skinWidth) * i;
            if (!IsOverlapping(candidate, radius)) return candidate;
        }
        return center;
    }

    /// <summary>
    /// start → end 로 구를 이동시키되, 벽에 닿으면 남은 이동량을 벽면에 투영해서 미끄러지게 한다.
    /// (KinematicMotor.Move 와 같은 원리)
    /// </summary>
    private Vector3 CollideAndSlide(Vector3 start, Vector3 end, float radius)
    {
        Vector3 pos = start;
        Vector3 remaining = end - start;

        for (int i = 0; i < maxSlideIterations; i++)
        {
            float distance = remaining.magnitude;
            if (distance < 0.0001f) break;
            Vector3 dir = remaining / distance;

            if (!SphereCastNearest(pos, radius, dir, distance + skinWidth, out RaycastHit hit))
            {
                pos += remaining;
                break;
            }

            float allowed = Mathf.Max(0f, hit.distance - skinWidth);
            pos += dir * allowed;

            Vector3 leftover = dir * (distance - allowed);
            remaining = Vector3.ProjectOnPlane(leftover, hit.normal); // 벽면을 따라 미끄러짐
        }

        // 미끄러지다가 모서리를 돌아 캐릭터가 가려지는 경우 → 시작점에서 직선으로 다시 확인
        Vector3 toPos = pos - start;
        float len = toPos.magnitude;
        if (len > 0.0001f && SphereCastNearest(start, radius * 0.5f, toPos / len, len, out RaycastHit block))
            pos = start + toPos / len * Mathf.Max(0f, block.distance - skinWidth);

        return pos;
    }

    private bool SphereCastNearest(Vector3 origin, float radius, Vector3 dir, float distance, out RaycastHit nearest)
    {
        nearest = default;
        bool found = false;
        int count = Physics.SphereCastNonAlloc(origin, radius, dir, hits, distance, collisionMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            RaycastHit h = hits[i];
            if (h.distance <= 0f) continue;      // 시작부터 겹친 콜라이더 (GetSafeOrigin 으로 대부분 방지)
            if (IsIgnored(h.collider)) continue;
            if (!found || h.distance < nearest.distance) { nearest = h; found = true; }
        }
        return found;
    }

    private bool IsOverlapping(Vector3 position, float radius)
    {
        int count = Physics.OverlapSphereNonAlloc(position, radius, overlaps, collisionMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            if (!IsIgnored(overlaps[i])) return true;
        return false;
    }

    private bool IsIgnored(Collider col) => ignoreRoot != null && col.transform.IsChildOf(ignoreRoot); // 캐릭터 자신

    private void OnDrawGizmosSelected()
    {
        if (!useCollision) return;
        if (cam == null) cam = GetComponent<Camera>();
        Gizmos.color = Color.magenta;
        Gizmos.DrawWireSphere(transform.position, CollisionRadius);
    }
}

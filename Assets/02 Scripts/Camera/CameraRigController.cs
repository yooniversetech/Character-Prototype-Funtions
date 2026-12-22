using UnityEngine;

/// <summary>
/// 카메라 리그: 캐릭터 위치를 따라가고, 마우스 X 로 좌우(Yaw) 회전한다.
///
/// 리그의 "기준 축(위쪽)" 을 캐릭터가 붙어 있는 면의 Up(KinematicMotor.Up)에 맞춰 기울인다.
/// 자식인 Camera Pivot 의 상하 회전(±80° 제한)은 localRotation 이므로
/// 제한은 그대로 둔 채 기준 축만 바닥 → 벽 → 천장으로 꺾인다.
///  - 바닥: 기존과 동일 (Up = 월드 위)
///  - 벽: 기준 축이 벽의 법선 → 카메라는 벽에서 떨어진 쪽에서 캐릭터를 비춤
///  - 천장: 기준 축이 아래 방향 → 화면이 뒤집혀 천장이 "바닥" 처럼 보임
/// </summary>
[DefaultExecutionOrder(150)] // SnakeTrailBody(100, 몸 평균 Up 계산) 이후, CameraZoom(200) 이전
public class CameraRigController : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Transform playerBody; // 캐릭터의 목이나 머리위치
    [Tooltip("비워두면 playerBody 에서 자동으로 찾음")]
    [SerializeField] private KinematicMotor targetMotor;

    [Header("Settings")]
    private float mouseSensitivity = 150f;         // 마우스 감도
    private float moveSmoothing = 0f;                  // 현제 위아래 각도

    [Header("Surface Align")]
    [Tooltip("캐릭터가 붙은 면에 맞춰 카메라 기준 축을 기울일지 여부")]
    [SerializeField] private bool alignToCharacterUp = true;
    [Tooltip("기준 축이 새 면으로 돌아가는 속도 (낮을수록 부드럽게, 너무 낮으면 늦게 따라옴)")]
    [SerializeField] private float upAlignSpeed = 6f;
    [Tooltip("켜면 캐릭터 루트 대신 콜라이더 중심(Trail 모드에선 머리)을 따라감")]
    [SerializeField] private bool followColliderCenter = true;
    [Tooltip("Trail 모드에서 머리의 Up 대신 몸 전체의 평균 Up 을 기준 축으로 사용.\n" +
             "바닥→벽 전환 중엔 몸이 얼마나 올라갔는지에 비례해 0° → 45° → 90° 로 점차 기울어짐")]
    [SerializeField] private bool useBodyAverageUp = true;

    private SnakeTrailBody trailBody;

    private Quaternion rigRotation;    // 기준 축 + Yaw 가 합쳐진 리그 회전

    private void Start()
    {
        FindTarget();
        rigRotation = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
    }

    private void LateUpdate()
    {
        HandlePosition();
        HandleRotation();
    }

    private void FindTarget()
    {
        // 기존과 동일하게 "Player" 태그 오브젝트를 우선 사용 (Inspector 의 playerBody 는 태그가 없을 때만 사용)
        GameObject playerObj = GameObject.FindGameObjectWithTag("Player");
        if (playerObj != null)
            playerBody = playerObj.transform;

        if (targetMotor == null && playerBody != null)
        {
            targetMotor = playerBody.GetComponentInParent<KinematicMotor>();
            if (targetMotor == null) targetMotor = playerBody.GetComponentInChildren<KinematicMotor>();
        }

        if (targetMotor != null)
            trailBody = targetMotor.GetComponent<SnakeTrailBody>();
    }

    private void HandleRotation()
    {
        // 1) 기준 축(위쪽)을 캐릭터 Up 으로 부드럽게 기울임.
        //    현재 리그의 위쪽 → 목표 위쪽으로 "최소 회전" 만 적용해서, 바라보던 방향(Yaw)은 최대한 유지된다.
        Vector3 currentUp = rigRotation * Vector3.up;
        Vector3 targetUp = Vector3.up;
        if (alignToCharacterUp && targetMotor != null)
        {
            // 머리만 벽에 붙은 순간에는 몸 대부분이 아직 바닥 → 카메라는 바닥과 벽의 중간 정도만 기울어짐
            targetUp = (useBodyAverageUp && trailBody != null && trailBody.IsActive) ? trailBody.BodyUp : targetMotor.Up;
        }
        Vector3 newUp = Vector3.Slerp(currentUp, targetUp, 1f - Mathf.Exp(-upAlignSpeed * Time.deltaTime));
        rigRotation = Quaternion.FromToRotation(currentUp, newUp) * rigRotation;

        // 2) 마우스 X → 현재 기준 축을 중심으로 좌우 회전 (바닥에선 기존과 동일하게 월드 Y 축)
        float mouseX = Input.GetAxis("Mouse X");
        rigRotation = Quaternion.AngleAxis(mouseX * mouseSensitivity * Time.deltaTime, newUp) * rigRotation;

        rigRotation = Quaternion.Normalize(rigRotation); // 누적 오차 제거
        transform.rotation = rigRotation;
    }

    private void HandlePosition()
    {
        if (playerBody == null) return;

        Vector3 targetPosition = (followColliderCenter && targetMotor != null) ? targetMotor.ColliderCenter : playerBody.position;

        if (moveSmoothing == 0)
        {
            transform.position = targetPosition;
        }
        else
        {
            transform.position = Vector3.Lerp(transform.position, targetPosition, moveSmoothing * Time.deltaTime);
        }
    }
}

# 설치와 복구

이 문서의 경로 `C:\Games\rlyehshoujotaix_cl`은 예시입니다. 실제 `rlyehshoujotaix_cl.exe`가 있는 폴더를 사용하세요.

## 설치

1. **압축 해제 전 ZIP 차단 해제(권장)**: 브라우저에서 받은 설치 ZIP 파일을 마우스 오른쪽 클릭 → **속성** → **일반** 탭 하단의 **보안: `차단 해제` 체크 → 적용/확인**을 누릅니다.
   - 반드시 **압축을 풀기 전** ZIP 파일에 적용해야 내부 스크립트(`INSTALL.cmd`, `Install.ps1`)와 DLL 전체의 인터넷 차단 표시가 함께 제거되어 SmartScreen 경고 및 DLL 로드 오류를 예방할 수 있습니다.
   - `차단 해제` 항목이 표시되지 않으면 이미 차단 표시가 없는 상태이므로 그대로 진행합니다.
   - 이미 압축을 푼 상태라면 압축 해제 폴더를 지우고 ZIP에 차단 해제를 적용한 뒤 다시 푸는 것이 가장 확실합니다.
2. 게임을 종료하고 ZIP 전체를 게임 폴더 밖의 **짧은 새 폴더**(예: `C:\rlyeh-ko`)에 풉니다.
   - 게임 폴더 안에 바로 풀면 설치 도구가 중단됩니다.
   - 경로가 너무 길면 Windows 기본 경로 길이 제한(260자)으로 압축 해제나 설치가 실패할 수 있습니다. `payload`만 수동 복사하면 자동 백업 기록이 생기지 않습니다.
3. 기존 다른 번역 패치가 있다면 게임 밖에 백업하고 먼저 제거합니다. 설치 도구는 다른 플러그인/patcher DLL을 발견하면 중단하며 자동 삭제하지 않습니다.
4. `VERIFY.cmd`로 파일 무결성을 검사합니다.
5. `INSTALL.cmd`를 실행합니다. (`Windows의 PC 보호` 창이 뜨면 `추가 정보` → `실행`을 누릅니다.)
   - 일반적인 DMM/게임 경로에 `rlyehshoujotaix_cl.exe`가 감지되면 기본 경로로 제안합니다. 그대로 `Enter`를 누르거나, `B`를 입력해 Windows 폴더 선택 창에서 고르거나, 폴더 경로를 직접 붙여넣을 수 있습니다.
   - 설치 도구는 변경될 파일의 이전 바이트를 `게임폴더/RlyehPatchBackups/<시각-ID>/before/`에 저장하고 `manifest.json`을 기록합니다.
6. 평소 사용하던 DMM 런처로 실행합니다. 첫 실행은 BepInEx interop 생성 때문에 오래 걸릴 수 있습니다. 번역에 필요한 hdTrans DLL과 사전은 모두 동봉합니다.

PowerShell에서 직접 실행할 수도 있습니다. Windows PowerShell 5.1과 PowerShell 7을 지원 대상으로 합니다.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -Mode VerifyPackage
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -Mode Plan -GameRoot 'C:\Games\rlyehshoujotaix_cl'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -Mode Install -GameRoot 'C:\Games\rlyehshoujotaix_cl'
```

`Plan`은 대상 파일을 비교하고 변경 개수만 출력합니다. 대상 게임 폴더에 쓰지 않습니다.
실행 정책 옵션은 해당 프로세스에만 적용되며 시스템 정책을 변경하지 않습니다.
새 패키지를 풀 때 이전 패키지 폴더 위에 덮어 풀지 마세요.

## v0.3.4 및 이전 버전에서 업데이트

게임을 종료하고 v0.4.1 ZIP을 새 폴더에 풀어 같은 게임 경로에 설치합니다.
플러그인과 필요한 데이터를 갱신하며, 기존 설정·캐시는 보존합니다. v0.4.0과 동봉 사전·엔진·문장집이 같으면 기존 캐시를 사용합니다. 처음 보는 문구에는 번역 시간이 걸릴 수 있습니다.
업데이트가 기록한 새 `manifest.json`으로 복구하면 업데이트 이전 버전의 관리 파일로 돌아갑니다.
이번 버전은 이전과 관리 파일이 같지 않으므로 새 복구 기록을 보관하세요.

동일한 v0.4.1을 다시 설치하면 파일이 모두 일치할 때 변경 0건을 표시합니다.
이 경우 새 복구 기록을 만들지 않으며, 원래 설치의 `manifest.json`을 사용합니다.

## 기존 RlyehTextFix에서 이전

게임을 종료하고 기존 BepInEx·XUnity·RlyehTextFix·설정·캐시·dotnet 등 예전 패치 파일을
게임 폴더 밖에 백업한 뒤 제거합니다. 게임 실행 파일과 원본 자산은 보존하세요.
이 패키지를 새로 설치하면 레거시 DLL이나 번역 CDN 없이 동봉 hdTrans로 동작합니다.
기존 XUnity 캐시를 새 플러그인의 `cache/`에 복사하지 마세요.
이전 설치의 파일 구성이 불확실하면 DMM의 게임 파일 복구 후 새 패치를 설치합니다.

## 설정과 동봉 사전

최초 실행 후 `BepInEx/config/local.rlyeh.korean.cfg`가 생성됩니다.

```ini
[General]
Enabled = true

[Images]
Enabled = true

[Scenarios]
Enabled = true

[Local]
Dictionary =
TranslateUi = true

[Diagnostics]
TranslationDelayMs = 0
TraceDisplay = false
TraceCatalog = false
```

기존 설정이 있으면 보존합니다. `Dictionary`가 비어 있어야
`BepInEx/plugins/Rlyeh.Localizer/native/hdtrans-data/dicts.hdsnap`을 사용합니다.
값을 지정하면 그 로컬 파일을 사용하며, 상대 경로는 플러그인 폴더 기준입니다. 지정한 파일이 없으면 로그를 남기고 이번 실행에는 동봉 사전을 사용합니다. 기존 설정값은 바꾸지 않습니다.
원문 유지/오류가 발생해도 온라인 번역으로 전환하지 않습니다.
용어집과 사전·엔진이 달라지면 별도 캐시를 사용합니다. 업데이트는 게임을 종료하고 진행합니다.
F2로 한국어화를 전체 전환하며 마지막 선택을 저장합니다. 기존 화면은 이동·재로딩 후 반영될 수 있습니다.
업데이트 이전에 F2로 꺼둔 상태라면 업데이트 후에도 OFF이며 F2로 다시 켤 수 있습니다.

### v0.4.1의 사전 관리

native/hdtrans-data/user 아래 names.txt, userdict.txt, hdtrans.config.yaml은 설치할 때 배치합니다.
기존 내용이 다르면 설치기가 백업 후 교체합니다. 이 세 파일을 편집했다면 작업본을 별도로 보관하세요.
게임을 시작할 때마다 덮어쓰지 않습니다. 추가 사전이나 설정 변경으로 동봉본과 달라지면 디스크 번역 캐시를 재사용하지 않습니다.
실행 도중 사전 폴더의 변경을 감지하면 재시작까지 번역 캐시를 중지합니다. 사전 편집 후에는 재시작을 권장합니다.
F2 설정 저장이 실패해도 이번 실행에서 선택한 언어는 유지됩니다.

hdTrans가 사전 오류를 알리더라도 엔진 초기화가 성공하면 가능한 번역은 계속합니다. 기본 설정에서는 잘못된 행이 포함된 사전 파일 전체가 적용되지 않을 수 있습니다. 이때 이번 실행의 번역 결과는 메모리에만 보관합니다. 로그에서 오류 파일과 줄을 확인하고 고친 뒤 게임을 다시 시작하세요. 탐색기 메타 파일과 동봉 YAML 설정의 CRLF·LF 차이는 시작 시 기존 캐시를 재사용할 수 있습니다.

## 복구

게임을 종료한 뒤 이번 설치본의 복구 도구를 사용하세요. 최신 미복구 기록부터 한 단계씩 진행합니다.
직접 오래된 기록을 지정하면 중단합니다. 더 새로운 형식의 기록은 해당 버전의 설치기가 필요합니다.
파일 검증 후 기록 저장이 중단되면 해당 기록을 보관하고 복구를 다시 실행하세요. 백업은 원래 게임 폴더 안의 위치를 유지해야 합니다.

1. **`RESTORE.cmd` 실행(간편 복구)**: `RESTORE.cmd`를 더블클릭하면 게임 폴더와 `RlyehPatchBackups` 안의 최신 백업 영수증 목록을 표시합니다. 번호 선택(기본 `[1]`) 또는 `B`(파일 선택 창)로 `manifest.json`을 고른 뒤 `Y`를 입력해 복구합니다.
   - 특정 백업의 `manifest.json` 파일을 `RESTORE.cmd` 아이콘 위로 끌어다 놓아 바로 복구할 수도 있습니다.
2. **PowerShell 직접 실행**: 설치 출력에 나온 `manifest.json` 경로를 직접 지정합니다.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -Mode Restore -Receipt 'C:\Games\rlyehshoujotaix_cl\RlyehPatchBackups\<시각-ID>\manifest.json'
```

해당 설치에서 추가한 파일은 제거하고, 덮어쓴 파일은 이전 바이트로 돌립니다.
사용자가 설치 후 관리 파일을 수정했다면 복구 전에 중단합니다. 변경본을 먼저 별도 보존하세요.
실행 중 생성된 캐시·설정·interop·로그는 유지하며 게임 실행 파일과 자산을 수정하지 않습니다.
여러 버전을 설치했다면 최신 백업부터 역순으로 복구합니다. 설치가 중간에 실패한 경우에도 이미 기록된 receipt로 복구할 수 있습니다.

### 게임 폴더를 옮겼다면

게임과 `RlyehPatchBackups`를 함께 이동한 경우에만 사용합니다. 게임을 종료하고 설치 ZIP을 푼 폴더에서 PowerShell을 열어 새 경로를 지정하세요.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -Mode Relink -GameRoot 'D:\Games\rlyehshoujotaix_cl'
```

기록에 있는 이전 경로와 현재 경로를 확인하세요. 본인이 이동한 같은 게임이라면 `RELINK`를 입력합니다. 설치기가 활성 기록의 백업과 최신 파일 상태를 대조한 후 경로를 다시 연결합니다. 게임 파일은 변경하지 않습니다. 도중에 종료됐다면 같은 절차를 반복하세요. 끝나면 설치 또는 복구를 다시 실행합니다.

### 복구 기록에 문제가 있다면

- 설치가 중단됐다면 `RESTORE.cmd`를 실행해 최신 기록부터 중단된 단계까지 복구합니다. 파일이 모두 같다는 이유로 미완료 기록이 사라지지 않습니다.
- 번호가 붙은 백업 폴더의 `manifest.json` 누락·손상 시 해당 폴더와 기록을 원래 상태로 돌려놓으세요. 다른 기록으로 대신하거나 백업 전체를 삭제하면 복구 순서를 잃을 수 있습니다.
- `.stage-`로 시작하는 준비 폴더는 게임 파일이 바뀌기 전의 임시 백업입니다. 복구에 사용하지 않습니다. 예전 설치기의 번호 폴더는 준비 중 실패한 것이 확실할 때만 별도로 보관한 뒤 다시 시도하세요.
- 읽기 전용 `-Mode Plan`은 충돌 DLL을 나열합니다. 실제 설치는 충돌 DLL이 있으면 중단합니다. 파일이 누락된 경우 ZIP 전체를 새 폴더에 풀고 보안 프로그램의 격리 내역을 확인하세요.

## 문제 확인

- 잠금·권한 오류 시 게임 종료와 폴더 쓰기 권한, 읽기 전용 속성을 확인합니다. 자동으로 관리자 권한을 요청하지 않습니다.
- 경로가 길면 짧은 폴더에 다시 풀어 보세요. 연결된 폴더나 정션은 실제 대상 경로에서 실행합니다.
- 잘못된 폴더를 골랐다면 다시 입력하거나 Q로 취소할 수 있습니다. 설치기는 숨김 DLL도 검사합니다.
- 운영체제의 Thumbs.db, desktop.ini, .DS_Store는 경고 후 건너뜁니다. 다른 미등록 파일은 허용하지 않습니다.


`BepInEx/LogOutput.log`에서 `Chainloader startup complete`, `Using bundled hdTrans dictionary`,
`hdTrans ready 0.9.9`, `Dynamic font ready`, `TMP Korean font ready`를 확인합니다.
현재 Unity 6000.3.5f2에서 기존 `Class::Init ... substitute` 경고는 알려진 대체 경로입니다.
게임 업데이트 후 특정 기능만 작동하지 않으면 로그에서 `Hooks`와 `disabled`가 함께 나온 줄을 확인하세요. 획득 연출·아포칼립스 이벤트·소환 확인창은 전용 기능이 꺼지면 해당 문구가 원문으로 남을 수 있습니다.
문제 신고에는 오류 부분만 사용하고 계정·인증 정보가 섞인 전체 로그를 그대로 공개하지 마세요.

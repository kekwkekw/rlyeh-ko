# Rlyeh Korean v0.3.4

Windows PowerShell 5.1 설치 도구(`Install.ps1`)의 드라이브 탐색·경로 검사 오류를 수정한 핫픽스 버전입니다.

런타임 번역 로직과 동봉 hdTrans 0.9.5·용어집·문장집·이미지·검수 시나리오 데이터는 **v0.3.3과 동일**합니다. 이미 v0.3.3을 정상 설치해 사용 중이라면 반드시 재설치할 필요는 없습니다.

## 변경 내용

- **D:·E: 드라이브가 없는 PC에서 설치·복구 중단 오류 수정 ([#8](https://github.com/kekwkekw/rlyeh-ko/issues/8))**: Windows PowerShell 5.1의 `Join-Path`가 존재하지 않는 드라이브에서 `DriveNotFoundException`을 발생시키던 문제를 수정했습니다. `[IO.Path]::Combine`과 실제 마운트된 고정 드라이브만 탐색하도록 변경했고, `dmmgame.cnf`의 `defaultInstallDir`도 함께 확인합니다.
- **OneDrive 바탕화면/문서 폴더 오탐지 수정**: OneDrive 클라우드 필터의 `ReparsePoint` 속성을 심볼릭 링크로 오인해 `Linked paths are not supported` 오류로 중단되던 문제를 수정했습니다. 실제 `SymbolicLink`와 `Junction` 차단은 그대로 유지합니다.
- **게임 폴더 내부 압축 해제 차단 가드 추가**: 설치 ZIP을 게임 폴더 안에 바로 풀고 `INSTALL.cmd`를 실행하면 중단하고 게임 폴더 밖의 새 폴더에 풀도록 안내합니다.
- **긴 경로(`MAX_PATH`) 여유 확보 및 입력 안정화**: 설치 중 임시 파일명 접미사를 단축해 Windows 기본 260자 경로 제한에 대한 여유를 29자 늘렸고, 입력 프롬프트의 null 처리 안전성을 보강했습니다.

## 설치·업데이트·복구

1. 게임을 종료합니다.
2. 다운로드한 `Rlyeh-Korean-0.3.4-hdTrans-0.9.5.zip`을 마우스 오른쪽 클릭 → **속성** → **일반** 탭 하단의 **보안: `차단 해제` 체크 → 확인**을 누릅니다. (`차단 해제` 항목이 없으면 그대로 진행합니다.)
3. ZIP 전체를 게임 폴더 밖의 **짧은 새 폴더**(예: `C:\rlyeh-ko`)에 풉니다.
4. `VERIFY.cmd` → `INSTALL.cmd` 순서로 실행하고 게임 폴더를 선택합니다.

기존 설정·번역 캐시는 보존됩니다. 복구는 `RESTORE.cmd` 또는 백업 `manifest.json` 지정으로 진행합니다.

[설치·복구 안내](INSTALL.md)

## 검증 범위

- Windows PowerShell 5.1 및 PowerShell 7에서 신규 `tests/InstallerUnitChecks.ps1` 15개 통과: 미존재 드라이브(`Z:`) 포함 자동 탐색, 실제 `Junction` 차단 vs OneDrive 클라우드 폴더 허용, 게임 폴더 내부/하위 압축 해제 차단, 한글·공백·`[1]`·`&` 특수문자 경로의 검증·설치·재설치(0건)·복구.
- 실제 `v0.3.3 → v0.3.4` 업그레이드·재설치·복구·수정 파일 거부 회귀 검사(`tests/InstallerChecks.ps1`) 통과.
- `CoreChecks` 92개 및 `.github/scripts/audit-source.py` 통과.
- 런타임 번역 기능과 게임 데이터는 v0.3.3과 동일하므로 추가 게임 실기는 생략했습니다.

## 배포 파일

- `Rlyeh-Korean-0.3.4-hdTrans-0.9.5.zip`: 일반 사용자용 설치 패키지, 라이선스와 대응 소스 포함
- `rlyeh-localizer-0.3.4-source.zip`: 프로젝트 소스와 검수 데이터
- `SHA256SUMS.txt`: 두 ZIP의 SHA-256

[라이선스 안내](../THIRD_PARTY.md) · [소스와 재빌드](../SOURCE_CODE.md)

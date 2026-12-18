# 2단계 이후. WinUI 3로 구현하는 Windows 뷰어

[프로젝트 개요](../README.md) · [화면 비교](01-design.md)

## 구현 방향

사용자가 고른 시안의 본문 스타일과 렌더러를 그대로 가져옵니다. 앱은 **C# + WinUI 3(Windows App SDK) + WebView2**로 구성합니다. 웹 기술은 본문과 본문 내부의 조작에 사용하고, 창·메뉴·파일·설정은 Windows 앱에서 관리합니다. 브라우저에서 동작한 시안도 WebView2에서 글꼴, 배율, 접근성, 키보드 포커스를 다시 검증합니다.

| 영역 | 권장 위치 | 책임 |
|---|---|---|
| 데스크톱 앱 | `src/MarkdownViewer.Desktop/` | WinUI 3 창, CommandBar, 파일 열기 및 드롭, 앱 실행 인수, 테마, WebView2 연결 |
| 문서와 설정 | `src/MarkdownViewer.Core/` | 경로 처리, 인코딩, 원본 변경 감지, 최근 문서, 읽기 위치, JSON 저장 |
| 공통 렌더러 | `src/MarkdownViewer.Renderer/` | HTML/CSS/TypeScript, 문서 표시, 목차, 검색, 코드 복사, 위치 복원 |
| 테스트 | `tests/` | 경로·설정 단위 테스트, 렌더링 회귀 테스트, 앱 실행과 사용자 흐름 검증 |
| 개인 비교 화면 | `design/` | 시안 선택 근거와 로컬 재생성 방법. 사용자의 실제 원문과 사본은 배포에서 제외 |

이 경로는 기본 제안입니다. 패키지와 솔루션 구조는 실제 사용 가능한 WinUI 템플릿과 기존 렌더러를 먼저 확인하고 정합니다. 루트 아래 동일한 프로젝트 폴더를 중복 생성하지 않습니다.

## 개발을 시작할 때

1. 선택한 시안과 개인 설정을 기록합니다. 별도 지시가 없다면 개인용 Windows x64, 직접 실행하는 비패키지형(unpackaged) 앱과 포터블 ZIP을 우선합니다.
2. 개발 PC에서 `dotnet --list-sdks`, `dotnet new list winui`, 실제 템플릿의 도움말, Windows SDK, 빌드 도구, WebView2 Runtime을 확인합니다. Visual Studio 구성 요소와 Windows App SDK 버전은 프로젝트를 만드는 시점에 확인합니다. 이 문서 작성 시점에는 WinUI 빌드·실행을 시험하지 않았습니다.
3. 호환되는 지원 버전의 .NET과 안정 버전 Windows App SDK, 공식 C# WinUI 3 빈 앱 템플릿을 사용합니다. 기존 파일에 덮어쓰는 옵션을 피합니다. 전역 구성 변경이 필요하면 실제로 빠진 항목과 영향만 설명합니다.
4. 먼저 빈 창을 빌드하고 실제 출력 EXE를 실행해 제목과 응답을 확인합니다. 이후 선택한 렌더러를 연결합니다. WinUI 네이티브 도구 모음과 본문에 같은 버튼을 중복 배치하지 않습니다.

Microsoft의 [WinUI 앱 시작 가이드](https://learn.microsoft.com/en-us/windows/apps/get-started/start-here)와 [WinUI 3에서 WebView2 사용하기](https://learn.microsoft.com/en-us/microsoft-edge/webview2/get-started/winui)를 참고합니다. 후자의 패키지형 예제를 참고할 때 실제 배포 방식의 차이를 확인합니다.

## 창과 렌더러의 연결

- `Microsoft.UI.Xaml.Controls.WebView2`를 창에 넣습니다. [EnsureCoreWebView2Async](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.webview2.ensurecorewebview2async)를 기다린 뒤 탐색·메시지·리소스 정책을 연결합니다.
- 번들에 포함된 앱 전용 화면을 로드합니다. [WebView2 로컬 콘텐츠 처리](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/working-with-local-content)를 참고해 앱 정적 리소스만 가상 호스트에 매핑합니다. 문서 폴더 전체나 디스크 루트를 웹에 노출하지 않습니다.
- 렌더러에서 준비 신호를 보낸 뒤 C#이 선택한 파일과 설정을 구조화한 JSON으로 전달합니다. 앱 시작 인수로 넘어온 첫 파일도 이 시점까지 보관합니다. 문서마다 구분값을 붙여 늦게 도착한 이전 결과가 새 화면을 덮지 않게 합니다.
- 렌더러가 블록을 만들고 서식·도식 처리를 마치면 목차와 완료 상태를 돌려줍니다. 본문 세로 스크롤은 한 곳에서 관리하고, 표와 긴 코드만 필요한 경우 별도로 가로 스크롤합니다.
- 파일 선택은 [Windows App SDK 파일 선택기](https://learn.microsoft.com/en-us/windows/apps/develop/files/using-file-folder-pickers)의 지원 범위를 확인하고 실제 앱 창에 연결합니다. 사용자 설정, 최근 문서, 북마크 및 WebView2 데이터는 사용자 프로필의 쓰기 가능한 위치에서 관리합니다. 기본 제안은 `%LOCALAPPDATA%\MarkdownViewer\`입니다.

## 표시 품질과 안전성

초기 라이브러리 후보는 markdown-it, Shiki, Mermaid, DOMPurify이며 수식은 KaTeX, 아이콘은 필요할 때 Lucide를 검토합니다. 한글과 영문 코드에 각각 Pretendard, JetBrains Mono를 우선 비교합니다. 배포에 포함하는 패키지와 글꼴의 라이선스 및 고지 조건을 확인합니다.

- 기본 Markdown, 표·체크리스트·취소선, 인라인 코드, 코드 언어 표시와 복사, 앵커와 링크, 로컬 이미지·SVG, Mermaid를 우선 지원합니다. 알 수 없는 언어는 일반 코드로 읽을 수 있게 합니다. 원본을 실행하는 기능은 두지 않습니다.
- 원문 HTML은 기본 비활성화하고 문서 이동에 필요한 안전한 앵커 등은 검증 후 제한적으로 허용합니다. 렌더링한 HTML과 SVG도 용도에 맞춰 정제합니다. 사용자가 지정한 문서의 본문, 링크, 다이어그램이 앱 권한으로 실행되지 않게 합니다.
- [WebView2 보안 지침](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security)에 따라 호스트 메시지의 발신 출처, 형식, 동작, 문서 식별자를 검사합니다. 임의 명령 실행 또는 광범위한 파일 API를 노출하지 않습니다.
- 상대 경로는 현재 문서를 기준으로 해석합니다. 경로를 정규화하고 상위 폴더 이동, 링크·접합점, UNC 등 허용 범위를 벗어난 위치를 점검합니다. 프로젝트 밖 자료는 사용자가 선택한 범위 내에서만 엽니다. 외부 이미지는 기본 자동 다운로드를 끄고 웹 링크는 사용자 동작으로 기본 브라우저에서 엽니다.
- 문서가 바뀌면 저장 중 잠금과 임시 파일 교체를 고려해 변경 이벤트를 모아 재시도합니다. 위치 복원은 근처 제목 경로, 문단 텍스트 일부, 화면 내 상대 위치 순으로 찾습니다. 같은 제목이 여러 번 나와도 구분합니다.
- 파일을 읽지 못하거나 도식 하나에 오류가 있어도 전체 앱이 종료되지 않아야 합니다. 오류와 재시도 방법을 표시하고 원본을 덮어쓰지 않습니다.

## 구현 우선순위와 검증

| 차례 | 구현 | 완료 확인 |
|---|---|---|
| 1. 읽기 | 파일 열기, 선택한 화면, 코드·표·이미지·도식, 목차와 본문 검색 | 예시 원문과 별도 기술 문서를 실제 WinUI 창으로 열고 마지막 절까지 읽습니다. 결과 수와 표시 오류를 비교합니다. |
| 2. 설정 | 글꼴·크기·폭·행간, 테마, 집중 모드, 현재 목차, 위치 복원 | 밝은색·어두운색, 작은 창과 넓은 창, DPI 변경, 키보드 조작, 재실행 시 저장과 복원을 확인합니다. |
| 3. Windows 사용성 | 실행 인수, 드롭, 문서 간 이동과 뒤로 가기, 자동 갱신, 최근 문서, 외부 편집기 | 공백·한글이 포함된 경로, 읽기 전용 파일, 사라진 파일, 읽던 절 앞에 문단을 추가한 복사본으로 검증합니다. |
| 4. 배포 | x64 폴더 형태의 ZIP, 실행 및 연결 안내 | 다른 위치에 압축을 풀어 오프라인으로 실행합니다. 번들 자산 누락, 개인 경로·샘플 유출, 외부 통신 여부, 원본 해시를 확인합니다. |

정상 문서 외에 긴 코드와 넓은 표, 잘못된 Mermaid, 깨진 이미지, 중복 제목, 허용하지 않은 링크도 합성 테스트에 포함합니다. 첫 표시 시간과 큰 문서 전환 시간은 환경·파일 크기·반복 횟수와 함께 기록합니다. 앱 창을 실행했는지, 파일과 본문이 실제 표시됐는지, 사용자 조작을 확인했는지 나눠 보고합니다.

### 배포할 때 주의할 점

.NET 런타임 포함 여부, Windows App SDK 자체 포함 여부, WebView2 Runtime 설치 여부는 각각 확인합니다. [Windows App SDK 자체 포함 배포](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)와 [WebView2 런타임 배포](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution)를 참고합니다. 단일 EXE를 전제로 잡지 않습니다. 개발 PC에서 압축 해제 후 실행한 결과와 깨끗한 PC에서 확인한 결과를 구분합니다.

기본 앱 연결은 사용자가 선택할 수 있도록 안내합니다. 연결 변경 전에도 EXE에 문서 경로를 전달하는 방법과 파일 열기·드롭이 동작해야 합니다. 탭, 폴더 전체 검색, 수식, 독서 진행률, 원문과 분리한 메모·하이라이트 등은 이후 사용 경험에 따라 추가합니다.

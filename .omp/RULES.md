# GitHub CLI 계정

이 저장소에서는 GitHub CLI를 항상 `christian289` 계정으로 사용한다.

- `gh` 명령이나 원격 git 작업(`push`, `fetch`, `pull`) 전에 활성 계정을 확인하고, 다르면 전환한다.

  ```sh
  gh api user --jq .login          # christian289 여야 한다
  gh auth switch -u christian289
  ```

- `GH_TOKEN`/`GITHUB_TOKEN` 환경 변수가 있으면 전환한 계정보다 우선하므로, 설정되어 있으면 해제한다.
- 원격 저장소: `christian289-playground/dotnetwasm-ray`
- 커밋은 `feat: 모래 도구 추가`처럼 관례형 접두사와 한글 설명으로 나눈다. 푸시는 요청된 배포 범위에서만, 로컬 검증을 마친 뒤 한 번으로 모은다. 강제 푸시하지 않는다.

# .NET WebAssembly 실험실

- Blazor 없이 `Microsoft.NET.Sdk.WebAssembly`를 쓴다. 계산은 C#, 입출력은 JS로 분리한다. 캔버스는 프레임당 한 번 RGBA 버퍼를 넘긴다. 픽셀마다 JS를 호출하지 않는다.
- GitHub Pages는 정적 호스팅이다. COOP/COEP 헤더나 공유 메모리에 의존하지 않는다. .NET은 단일 스레드로 실행한다. 별도 Worker는 메시지만 주고받는다.
- `dotnetwasm-toy`는 목록만 제공한다. `dotnetwasm-{sand,ray,chip8,inspector,playground}`는 각각 독립 저장소와 Pages 사이트다. 사이트 간 이동은 공개 주소로, 사이트 내부 모듈·워커·리소스는 상대 경로로 참조한다. 사용자 파일과 코드는 브라우저에서만 처리한다.
- 각 저장소에서 `npm ci`, `npm run build`, `npm test`로 해당 저장소의 하위 경로를 확인한다. GitHub Actions에서 검증된 정적 파일만 Pages에 직접 배포한다. 앱은 `publish/wwwroot`를 기준으로 `_framework`를 빠뜨리지 않는다. Jekyll을 거치지 않는다. 브랜치 게시로 바꿀 때는 게시 루트에 `.nojekyll`이 필요하다.

# 레이 트레이서

## 사용 기술과 역할

- .NET 11 WebAssembly에서 C#과 `System.Numerics.Vector3`로 광선의 진행 방향, 물체와의 교점, 픽셀 색을 계산한다. `src/RayLab.cs`의 `[JSExport]` 메서드가 JavaScript와의 호출 경계다.
- `src/wwwroot/main.js`는 키보드·포인터 입력, 렌더링 일정, PNG 저장을 맡는다. `src/wwwroot/lab.js`는 .NET 런타임을 시작하고 고정된 RGBA 배열을 `ImageData`로 읽어 Canvas 2D에 그린다. WASM 메모리가 커져 버퍼가 바뀌면 뷰를 다시 만든다.
- `scripts/build.mjs`는 같은 소스를 인터프리터(`./`)와 사전 컴파일(AOT, `./aot/`)로 게시한다. AOT가 중간 언어(IL) 메서드 본문을 제거할 수 있으므로 `--artifacts-path`를 분리한다. `scripts/smoke.mjs`는 Playwright로 두 빌드의 렌더링·측정·PNG 저장을 검사한다.

## 구현 방식

- `src/Scene.cs`는 바닥·구·정육면체·원기둥 중 광선이 가장 먼저 만나는 물체를 찾는다. `src/Tracer.cs`는 재질에 따라 반사·굴절과 그림자를 계산하고, 빗나간 광선은 `src/Sky.cs`의 하늘 색상표와 태양광으로 처리한다. 곡면 법선은 반복 반사 때 오차가 커지지 않도록 단위 벡터로 정규화한다.
- 시점이나 설정을 바꾸면 누적을 초기화하고 블록 단위 미리보기를 먼저 그린다. `src/Renderer.cs`는 화면 중앙부터 32×16 타일을 순회하며 가장자리는 남은 크기만 처리한다. 매번 픽셀 안의 표본 위치와 광원 방향을 바꿔 색을 누적하고, 평균에 노출·톤 매핑·sRGB 변환을 적용한다.
- 속도 측정은 화면 설정과 별개로 240×150, 반사·굴절 4회로 고정한다. 예열 1회 뒤 누적값과 시간을 초기화하고 픽셀당 4표본을 계산한다. 실행 방식별 계산 시간과 광선 수를 `localStorage`에 기록하고 `storage` 이벤트로 다른 탭의 비교표를 갱신한다.

## 기술적 한계

- GPU나 작업 스레드 없이 브라우저 주 스레드에서 계산한다. `MessageChannel`로 다음 작업에 제어를 넘기지만 24ms는 타일 사이에서 확인하는 목표 시간이지 프레임 상한이 아니다. 해상도·표본 수·반사 횟수가 늘면 완성까지 더 오래 걸리고 입력이 늦어질 수 있다.
- 장면은 코드에 정의된 도형으로 한정된다. 유리는 표본마다 반사와 굴절 중 한 경로만 추적하고, 반사 한도에 이르면 하늘이나 바닥 평균색으로 근사한다. 표본이 적으면 유리와 부드러운 그림자에 노이즈가 남는다.
- 비교 시간은 렌더러의 계산 시간으로, 런타임 다운로드·시작과 캔버스 표시 시간은 제외한다. 기기와 브라우저에 따라 배속이 달라진다. 브라우저가 저장소 접근을 차단하면 현재 측정값은 표시되지만 탭 간 결과 공유는 되지 않는다.

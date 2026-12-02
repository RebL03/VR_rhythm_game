# VR_rhythm_game
CSE4330 final project
# 개인 동작 범위에 맞춘 앉아서 하는 VR 리듬게임

## 앉은 자세에서 플레이어의 가동 범위를 설정하고, 버튼 클릭(Button), 손목 회전(Wrist), 팔 전체 휘두르기(Arm) 세 가지 입력 방식으로 4레인 리듬게임을 진행하여 정확도를 비교

## 환경
- Unity 6.3 LTS(6000.3.27f1), URP
- Meta Quest 3S(Android 빌드, USB로 Build And Run)
- Meta XR SDK(OVRCameraRig, OVRInput)
## 파일
- `RhythmGame.cs`: 게임 전체 로직(범위 설정, 튜토리얼, 채보 불러오기, 판정, 로그 저장, 곡별 배경)
- `charts/`: 곡별 채보 파일(`시각(초) 레인(0~3)` 한 줄에 노트 하나, `#`은 주석)
  - `Summer_chart.txt`, `Flower_chart.txt`
- 음원과 배경 이미지는 저작권 때문에 제외.
## 사용 방법
1. 씬에 `RhythmGame` 컴포넌트를 붙인 오브젝트를 만들고 OVRCameraRig를 둔다.
2. Inspector의 Songs에서 Medium/Hard `SongSlot`에 음원(AudioClip)과 채보(TextAsset)를 지정한다.
3. Background에서 Easy/곡별 Skybox 재질(Skybox/Panoramic, 180 Degrees)을 지정한다. 배경은 Unity 기본 배경을 사용해도 된다.
4. Build And Run으로 Quest 3S에 설치한다.
## 조작 (게임 안)
- 오른쪽 썸스틱 위: 곡 변경(Easy=작은 별, Medium=Summer, Hard=Flower Dance)
- 썸스틱 아래: 동작 범위 설정
- A 버튼: 범위 설정 시작
- 왼쪽 썸스틱 클릭: 커서 궤적 표시 순환(없음, 점, 흰색 선, 점과 흰색 선 둘 다)
- B 버튼: 입력 방식(Button/Wrist/Arm) 변환
## 진행 순서
동작 범위 설정->튜토리얼(작은 별)->본 게임. 판정 창은 오차 약 0.15초.
## 로
플레이마다 판정과 손ㅁㄴㅇㄹ 위치 로그를 저장한다 (`Application.persistentDataPath`).
실험 참가자는 P02~P07 번호로만 구분한다.

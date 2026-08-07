# SoftBody Snake

## Unity HDRP visual slice

The active Unity 6.5 HDRP project lives in `unity/`. Open that directory in
Unity Hub. The old empty URP/HDRP template projects are not part of the
repository anymore.

`Assets/SoftBodySnake/Scenes/Game.unity` is the production vertical slice. It
uses the approved Blender runtime mesh with the reviewed gel/shell materials,
soft caustics, sand relief and a persistent compacted-sand trail. `R` resets
the session and clears the trail, `Space` pauses/resumes, and mouse movement
drives the FEM head. Apple pickup increments the score, adds a tail section and
gradually thickens the body; fast wall or self-body impacts end the round.

To regenerate the scene after changing lookdev assets, run
`Soft Body Snake/Build Production Game Scene` from the Unity editor. The
diagnostic scenes remain `VisualSliceLookDev.unity` and `FEMMotionPreview.unity`;
the Python renderer and tests are retained as a reference/regression suite.

2D-игра с видом сверху, где желейная змейка является настоящим деформируемым
телом из треугольных конечных элементов. Голова активно ползёт к курсору, а всё
остальное тело пассивно тянется за ней под действием FEM-упругости, инерции,
контактов и анизотропного трения о песок.

Стены и несоседние участки тела мягко раздвигают сетку при обычном касании.
Поражение наступает только при быстром лобовом ударе головы в стену или в
удалённую секцию собственного тела; скольжение по касательной разрешено. Еда
увеличивает счёт, добавляет секции к хвосту, постепенно утолщает тело и немного
повышает его скорость.

## Технологии

- CUDA/CuPy — Projective Dynamics FEM solver на NVIDIA RTX 3060 Laptop;
- `pygfx` + `wgpu-native` — GPU scene renderer;
- D3D12 — принудительно выбранный графический backend на Windows;
- GLFW через `rendercanvas` — только нативное окно и события ввода;
- NumPy — игровая логика и подготовка небольших динамических mesh-буферов.

Pygame и ModernGL больше не используются. Рендер идёт прямо в swapchain без
чтения framebuffer обратно в CPU. Змея — объёмный динамический mesh с физическим
jelly-материалом, clearcoat/specular-бликом, alpha blending, направленным светом,
единой мягкой проекционной тенью и постпроцессным DDAA. Песок — полноразмерная процедурная
текстура с несколькими масштабами рельефа и минеральным зерном.

Голова и тело строятся как один индексированный mesh: у них общий материал,
непрерывные нормали и одна тень. Сужение хвоста заложено непосредственно в FEM-сетку;
визуальная поверхность проходит через её крайние узлы и заканчивается коротким
округлым колпачком вместо отдельного шара или плоского среза.

## Установка и запуск

Сборка рассчитана на эту конфигурацию: Windows, Python 3.13, NVIDIA GeForce RTX
3060 Laptop и актуальный драйвер с CUDA 13.x / D3D12.

```powershell
python -m venv .venv
.venv\Scripts\Activate.ps1
python -m pip install -e ".[dev]"
python -m softbody_snake
```

Либо без editable-установки:

```powershell
python -m pip install -r requirements.txt
python -m softbody_snake
```

Управление:

- мышь — направление ползания;
- `Space` — пауза;
- `R` — полный перезапуск и очистка следа;
- `F1` — FEM-сетка и диагностические показатели;
- `Esc` — выход.

Окно изменяет размер с сохранением виртуальной арены 1280×720 и корректным
letterbox-преобразованием координат мыши.

## Физика

Тело состоит из продольной сетки с тремя узлами по ширине и четырьмя
треугольными элементами между соседними секциями. CUDA-ядро выполняет
коротационную локальную проекцию всех элементов и собирает правую часть
Projective Dynamics; глобальные итерации решаются через cuBLAS в VRAM. Система
перестраивается только при росте.

Тяга и боковое рулевое ускорение приложены только к трём узлам головы. Заднего
хода нет: курсор сзади заставляет голову выполнить разворот. В теле нет активной
бегущей волны, поэтому хвост не виляет сам по себе. Низкая изгибная жёсткость
позволяет змее глубоко гнуться, а отдельные ограничения сохраняют длину без
превращения её в жёсткую трубу.

По мере добавления секций целевая скорость плавно возрастает до 135% начальной.
Тяга одновременно компенсирует растущие массу и песчаное сопротивление, поэтому
длинная змея действительно ускоряется, а не только получает более высокий
недостижимый лимит скорости.

## Проверка

```powershell
python -m pytest
python -m softbody_snake --headless --frames 600
```

Headless-режим не создаёт окно и завершится с ошибкой, если FEM solver породит
NaN или бесконечные значения.

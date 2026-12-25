# What the voice program contains

The package of the mod holds the program parts below. The two models are downloaded from their official pages. All are works of other people, unchanged unless noted. They run on the host's own PC.

| Part | Licence | Source |
|---|---|---|
| Chatterbox Multilingual, version 3, voice model by Resemble AI, ONNX version by Masterx | MIT, `chatterbox.txt` | https://huggingface.co/Masterx/chatterbox-multilingual-v3-ONNX |
| Whisper small by OpenAI, converted by SYSTRAN | MIT, `whisper.txt` and `faster-whisper.txt` | https://huggingface.co/Systran/faster-whisper-small |
| faster-whisper | MIT, `faster-whisper.txt` | https://github.com/SYSTRAN/faster-whisper |
| Python 3.12 (parts that are not needed were left out) | PSF, `runtime/LICENSE.txt` | https://github.com/astral-sh/python-build-standalone |
| CTranslate2 | MIT | https://github.com/OpenNMT/CTranslate2 |
| Intel OpenMP runtime, part of CTranslate2 | Intel Simplified Software License | https://www.intel.com/content/www/us/en/developer/articles/license/end-user-license-agreement.html |
| ONNX Runtime | MIT | https://github.com/microsoft/onnxruntime |
| tokenizers, huggingface_hub | Apache 2.0 | https://github.com/huggingface |
| NumPy with OpenBLAS | BSD-3-Clause | https://numpy.org |
| Smaller Python libraries | see the `*.dist-info` folders in `runtime/Lib/site-packages` | https://pypi.org |

PyAV and FFmpeg are not included; a small file stands in for them. NVIDIA libraries are not included either.
The first Whisper weights were published by OpenAI under the MIT licence; the copy on Hugging Face names Apache 2.0.

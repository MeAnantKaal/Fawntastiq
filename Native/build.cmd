@echo off
call "%ProgramFiles(x86)%\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul
cl /nologo /std:c++17 /O2 /EHsc /MT /LD Native\video.cpp /Fo:obj\video.obj /link /out:Vendor\DeskPairVideo.dll /implib:obj\video.lib mfplat.lib mfuuid.lib wmcodecdspuuid.lib ole32.lib oleaut32.lib strmiids.lib

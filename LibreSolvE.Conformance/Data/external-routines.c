/* Routines for ExternalRoutineTests, written the way the EES manual tells: functions and procedures get their numbers as linked lists,
   Fortran procedures as arrays. EXTERNAL_ONE builds a file with one routine, whose name is that of the file. */
#include <windows.h>
#include <stdio.h>
#include <string.h>

typedef struct Rec { double value; struct Rec *next; } Rec;
#define EES __declspec(dllexport) __stdcall

#ifdef EXTERNAL_ONE
/* The product of all inputs: a .DLF. */
double EES product(char s[256], int *mode, Rec *in)
{
    double p = 1;
    s[0] = 0;
    if (*mode == -1) { strcpy(s, "P = Product(a, b, ...)"); return 0; }
    for (; in; in = in->next) p *= in->value;
    return p;
}
#else
void EES DLFNames(char *s) { strcpy(s, "HeatLoss,Trouble,Echo"); }
void EES DLPNames(char *s) { strcpy(s, "MDAS"); }
void EES FDLNames(char *s) { strcpy(s, "Sorted"); }

/* A function that knows its units. */
double EES HeatLoss(char s[256], int *mode, Rec *in)
{
    s[0] = 0;
    if (*mode == -1) { strcpy(s, "q = HeatLoss(U, T_hot, T_cold)"); return 0; }
    if (*mode == -2) { strcpy(s, "W/m^2-K, K, K"); return 0; }
    if (*mode == -3) { strcpy(s, "W/m^2"); return 0; }
    printf("this must not disturb anyone\n");
    return in->value * (in->next->value - in->next->next->value);
}

/* Everything that can go wrong. */
double EES Trouble(char s[256], int *mode, Rec *in)
{
    static volatile double zero = 0;
    s[0] = 0;
    if (*mode < 0) return 0;
    switch ((int)in->value) {
        case 1: strcpy(s, "the first input is wrong"); *mode = 1; return 0;
        case 2: strcpy(s, "outside the range of the measurements"); *mode = -1; return 2;
        case 3: *(volatile int *)0 = 1; return 0;
        case 4: return *(volatile int *)&zero / *(volatile int *)&zero;
        case 5: ExitProcess(3);
    }
    return in->value;
}

/* The length of the text. */
double EES Echo(char s[256], int *mode, Rec *in)
{
    double n = (double)strlen(s) + (in ? in->value : 0);
    if (*mode >= 0) s[0] = 0;
    return n;
}

/* The example of the EES manual: product, quotient, sum and difference. */
void EES MDAS(char s[256], int *mode, Rec *in, Rec *out)
{
    double x = in->value, y = in->next ? in->next->value : 0;
    int n = 0;
    if (*mode == -1) { strcpy(s, "CALL MDAS(X, Y : A, B, C, D)"); return; }
    s[0] = 0;
    for (Rec *o = out; o; o = o->next) n++;
    if (n != 4) { strcpy(s, "MDAS expects to provide 4 outputs"); *mode = 2; return; }
    out->value = x * y; out = out->next;
    out->value = x / y; out = out->next;
    out->value = x + y; out = out->next;
    out->value = x - y;
}

/* Arrays, the way Fortran does it. */
void EES Sorted(char s[255], int length, int *mode, int *nin, double *in, int *nout, double *out)
{
    (void)s; (void)length;
    if (*mode < 0) return;
    for (int i = 0; i < *nout; i++) {
        int k = i;
        for (int j = i + 1; j < *nin; j++) if (in[j] < in[k]) k = j;
        double t = in[i]; in[i] = in[k]; in[k] = t;
        out[i] = in[i];
    }
}
#endif

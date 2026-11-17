using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace KinematikEuler.Models;

/// <summary>
/// Unveränderlicher Systemzustand für den Hydraulikzylinder: [x, v]^T
/// </summary>
public readonly record struct CylinderState(double Time, double X, double V);
